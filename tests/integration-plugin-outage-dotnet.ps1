$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    $values = @{}
    Get-Content -LiteralPath '.env.dotnet' | ForEach-Object { $pair = $_ -split '=', 2; if ($pair.Count -eq 2) { $values[$pair[0]] = $pair[1] } }
    function Api([string]$method, [string]$path, [string]$token, [object]$body = $null) {
        $args = @{ Uri = "http://127.0.0.1:8082$path"; Method = $method; Headers = @{ 'X-Tenant-Slug' = 'a'; Authorization = "Bearer $token" }; UseBasicParsing = $true }
        if ($null -ne $body) { $args.Body = $body | ConvertTo-Json -Depth 6; $args.ContentType = 'application/json' }
        $response = Invoke-WebRequest @args
        return @{ Data = ($response.Content | ConvertFrom-Json) }
    }
    function Login([string]$email, [string]$password) {
        $response = Invoke-RestMethod -Uri 'http://127.0.0.1:8082/api/auth/login' -Method Post -Headers @{ 'X-Tenant-Slug' = 'a' } -ContentType 'application/json' -Body (@{ email=$email; password=$password } | ConvertTo-Json)
        return $response.access_token
    }
    $admin = Login $values.DEMO_ADMIN_EMAIL $values.DEMO_ADMIN_PASSWORD
    $fixture = (& (Join-Path $PSScriptRoot 'setup-browser-exam.ps1') -Tenant 'a') | ConvertFrom-Json
    $student = Login $fixture.email $fixture.password
    $pluginStopped = $false
    try {
        $null = Api 'POST' '/api/plugins/notification/install' $admin
        $null = Api 'POST' '/api/plugins/notification/enable' $admin
        docker stop neducore-net-notification-plugin-1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not stop plugin' }
        $pluginStopped = $true
        $receipt = (Api 'POST' "/api/exam-attempts/$($fixture.attemptId)/submit" $student @{ idempotencyKey=[Guid]::NewGuid().ToString(); answers=@{ "$($fixture.questionId)"='outage test answer' } }).Data
        if (-not $receipt.id) { throw 'Submit response has no receipt ID' }
        $processed = $false
        $retried = $false
        for ($i=0; $i -lt 40; $i++) {
            $status = (Api 'GET' "/api/exam-attempts/receipts/$($receipt.id)" $student).Data
            $deliveries = @((Api 'GET' '/api/plugins/deliveries' $admin).Data)
            $delivery = $deliveries | Where-Object { $_.receiptId -eq $receipt.id } | Select-Object -First 1
            if ($status.status -eq 'Processed') { $processed = $true }
            if ($delivery -and $delivery.receiptId -eq $receipt.id -and $delivery.status -eq 'Retry') { $retried = $true }
            if ($processed -and $retried) { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $processed -or -not $retried) { throw "Core submission or plugin retry failed: processed=$processed retried=$retried" }
        docker start neducore-net-notification-plugin-1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not restart plugin' }
        $pluginStopped = $false
        $delivered = $false
        for ($i=0; $i -lt 100; $i++) {
            $deliveries = @((Api 'GET' '/api/plugins/deliveries' $admin).Data)
            $delivery = $deliveries | Where-Object { $_.receiptId -eq $receipt.id } | Select-Object -First 1
            if ($delivery -and $delivery.receiptId -eq $receipt.id -and $delivery.status -eq 'Delivered') { $delivered = $true; break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $delivered) { throw "Plugin did not recover: $($delivery.status)" }
        $events = @(docker exec neducore-net-notification-plugin-1 cat /data/notifications.jsonl) | ForEach-Object { $_ | ConvertFrom-Json }
        $copies = @($events | Where-Object { $_.ReceiptId -eq $receipt.id }).Count
        if ($copies -ne 1) { throw "Plugin journal has $copies copies of receipt $($receipt.id)" }
        $result = @{ receiptId=$receipt.id; coreProcessedDuringOutage=$processed; deliveryRetried=$retried; deliveredAfterRestart=$delivered; pluginEventCopies=$copies }
        $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root "results/qa04-plugin-outage-$(Get-Date -Format 'yyyyMMdd-HHmmss').json")
        $result | ConvertTo-Json
    } finally {
        if ($pluginStopped) { docker start neducore-net-notification-plugin-1 | Out-Null }
        try { $null = Api 'DELETE' '/api/plugins/notification' $admin } catch { Write-Warning 'Plugin cleanup needs inspection' }
    }
} finally { Pop-Location }
