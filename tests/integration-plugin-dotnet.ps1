$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    $values = @{}
    Get-Content -LiteralPath '.env.dotnet' | ForEach-Object { $pair = $_ -split '=',2; if ($pair.Count -eq 2) { $values[$pair[0]] = $pair[1] } }
    function Api([string]$method, [string]$path, [string]$tenant, [object]$body, [string]$token) {
        $headers = @{ 'X-Tenant-Slug' = $tenant }
        if ($token) { $headers.Authorization = "Bearer $token" }
        $args = @{ Uri = "http://127.0.0.1:8082$path"; Method = $method; Headers = $headers; UseBasicParsing = $true }
        if ($null -ne $body) { $args.Body = $body | ConvertTo-Json -Depth 6; $args.ContentType = 'application/json' }
        try { $response = Invoke-WebRequest @args; return @{ Status=[int]$response.StatusCode; Data=($response.Content | ConvertFrom-Json) } }
        catch [System.Net.WebException] { if (-not $_.Exception.Response) { throw }; return @{ Status=[int]$_.Exception.Response.StatusCode; Data=$null } }
    }
    function SubmitFixture([string]$tenant) {
        $fixture = (& (Join-Path $PSScriptRoot 'setup-browser-exam.ps1') -Tenant $tenant) | ConvertFrom-Json
        $login = Api 'POST' '/api/auth/login' $tenant @{ email=$fixture.email; password=$fixture.password } ''
        if ($login.Status -ne 200) { throw 'Student login failed' }
        $body = @{ idempotencyKey=[Guid]::NewGuid().ToString(); answers=@{ "$($fixture.questionId)"='plugin test answer' } }
        $submitted = Api 'POST' "/api/exam-attempts/$($fixture.attemptId)/submit" $tenant $body $login.Data.access_token
        if ($submitted.Status -ne 202) { throw "Student submit failed: $($submitted.Status)" }
        return @{ ReceiptId=$submitted.Data.id; AttemptId=$fixture.attemptId; Token=$login.Data.access_token }
    }
    $adminBody = @{ email=$values.DEMO_ADMIN_EMAIL; password=$values.DEMO_ADMIN_PASSWORD }
    $adminA = Api 'POST' '/api/auth/login' 'a' $adminBody ''
    $adminB = Api 'POST' '/api/auth/login' 'b' $adminBody ''
    if ($adminA.Status -ne 200 -or $adminB.Status -ne 200) { throw 'Admin login failed' }
    $tokenA = $adminA.Data.access_token
    $tokenB = $adminB.Data.access_token
    $catalog = Api 'GET' '/api/plugins/catalog' 'a' $null $tokenA
    if ($catalog.Status -ne 200 -or -not (@($catalog.Data) | Where-Object { $_.id -eq 'notification' -and $_.approved })) { throw 'Approved plugin catalog missing' }
    $apiBefore = docker inspect -f '{{.Id}}' neducore-net-api-1
    $initial = Api 'GET' '/api/plugins/' 'a' $null $tokenA
    if (@($initial.Data) | Where-Object { $_.pluginId -eq 'notification' -and $_.state -ne 'Uninstalled' }) {
        $null = Api 'DELETE' '/api/plugins/notification' 'a' $null $tokenA
    }
    try {
        $installed = Api 'POST' '/api/plugins/notification/install' 'a' $null $tokenA
        $enabled = Api 'POST' '/api/plugins/notification/enable' 'a' $null $tokenA
        if ($installed.Status -ne 200 -or $installed.Data.state -ne 'Installed' -or $enabled.Status -ne 200 -or $enabled.Data.state -ne 'Enabled') { throw 'Plugin install/enable failed' }
        $listB = Api 'GET' '/api/plugins/' 'b' $null $tokenB
        if (@($listB.Data) | Where-Object { $_.pluginId -eq 'notification' -and $_.state -ne 'Uninstalled' }) { throw 'Tenant B unexpectedly has plugin enabled' }
        $eventA = SubmitFixture 'a'
        $delivery = $null
        for ($i=0; $i -lt 40; $i++) {
            $all = Api 'GET' '/api/plugins/deliveries' 'a' $null $tokenA
            $delivery = @($all.Data) | Where-Object { $_.receiptId -eq $eventA.ReceiptId } | Select-Object -First 1
            if ($delivery -and $delivery.status -eq 'Delivered') { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $delivery -or $delivery.status -ne 'Delivered') { throw "Notification delivery failed: $($delivery.status)" }
        $events = @(docker exec neducore-net-notification-plugin-1 cat /data/notifications.jsonl) | ForEach-Object { $_ | ConvertFrom-Json }
        if (@($events | Where-Object { $_.ReceiptId -eq $eventA.ReceiptId -and $_.TenantId -eq $adminA.Data.tenantId }).Count -ne 1) { throw 'Plugin did not persist exactly one tenant A event' }
        $disabled = Api 'POST' '/api/plugins/notification/disable' 'a' $null $tokenA
        if ($disabled.Status -ne 200 -or $disabled.Data.state -ne 'Disabled') { throw 'Disable failed' }
        $afterDisable = SubmitFixture 'a'
        $eventB = SubmitFixture 'b'
        foreach ($item in @(@{ Event=$afterDisable; Tenant='a' }, @{ Event=$eventB; Tenant='b' })) {
            $processed = $false
            for ($i=0; $i -lt 40; $i++) {
                $status = Api 'GET' "/api/exam-attempts/receipts/$($item.Event.ReceiptId)" $item.Tenant $null $item.Event.Token
                if ($status.Status -eq 200 -and $status.Data.status -eq 'Processed') { $processed=$true; break }
                Start-Sleep -Milliseconds 500
            }
            if (-not $processed) { throw 'Submission processing was blocked by plugin state' }
        }
        $events = @(docker exec neducore-net-notification-plugin-1 cat /data/notifications.jsonl) | ForEach-Object { $_ | ConvertFrom-Json }
        if (@($events | Where-Object { $_.ReceiptId -in @($afterDisable.ReceiptId,$eventB.ReceiptId) }).Count -ne 0) { throw 'Disabled or other-tenant event reached plugin' }
        $removed = Api 'DELETE' '/api/plugins/notification' 'a' $null $tokenA
        if ($removed.Status -ne 200 -or $removed.Data.state -ne 'Uninstalled') { throw 'Uninstall failed' }
        $apiAfter = docker inspect -f '{{.Id}}' neducore-net-api-1
        if ($apiBefore -ne $apiAfter) { throw 'Core API container restarted during plugin lifecycle' }
        $result = @{ plugin='notification'; tenantA=$adminA.Data.tenantId; installed=$true; enabled=$true; deliveredReceipt=$eventA.ReceiptId; disabled=$true; disabledReceipt=$afterDisable.ReceiptId; tenantBReceipt=$eventB.ReceiptId; uninstalled=$true; coreContainerUnchanged=$true; duplicateDeliveries=0 }
        $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root "results/qa04-plugin-$(Get-Date -Format 'yyyyMMdd-HHmmss').json")
        $result | ConvertTo-Json
    } finally { $null = Api 'DELETE' '/api/plugins/notification' 'a' $null $tokenA }
} finally { Pop-Location }
