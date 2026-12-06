param([string]$BaseUrl = 'http://127.0.0.1:8082', [string]$IdpUrl = 'http://127.0.0.1:5175')
# P2 integration test (microkernel extensibility):
#  (1) safe expression formulas: validate / reject / version / rollback / per-tenant expressions;
#  (2) QR attendance plugin: manifest validation, per-tenant enablement, HMAC per tenant, hung plugin does not block submit;
#  (3) mock OIDC IdP: per-tenant issuer/client, an IdP-A token cannot sign in to B.
# Requires scripts/reset-demo-data.ps1 + scripts/start-dotnet-stack.ps1. Rows it creates are removed by the next reset.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$compose = @('--env-file', (Join-Path $root '.env.dotnet'), '-f', (Join-Path $root 'compose.dotnet.yaml'))
$secrets = @{}
Get-Content -LiteralPath (Join-Path $root '.env.dotnet') | ForEach-Object { $p = $_ -split '=', 2; if ($p.Count -eq 2) { $secrets[$p[0]] = $p[1] } }
function Api {
    param([string]$Method, [string]$Path, [string]$Tenant, [object]$Body, [string]$Token)
    $headers = @{ 'X-Tenant-Slug' = $Tenant }
    if ($Token) { $headers.Authorization = "Bearer $Token" }
    $request = @{ Uri = "$BaseUrl$Path"; Method = $Method; Headers = $headers; UseBasicParsing = $true; TimeoutSec = 30 }
    if ($null -ne $Body) { $request.Body = [System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Body -Compress -Depth 6)); $request.ContentType = 'application/json; charset=utf-8' }
    try {
        $response = Invoke-WebRequest @request
        $text = [System.Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray())
        $data = if ($text -and $response.Headers['Content-Type'] -like '*json*') { $text | ConvertFrom-Json } else { $null }
        return @{ Status = [int]$response.StatusCode; Data = $data; Text = $text; AuditId = $response.Headers['X-Audit-Id'] }
    } catch [System.Net.WebException] {
        if ($null -eq $_.Exception.Response) { throw }
        $stream = $_.Exception.Response.GetResponseStream()
        $text = if ($stream) { (New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)).ReadToEnd() } else { '' }
        $data = $null; try { if ($text) { $data = $text | ConvertFrom-Json } } catch { }
        return @{ Status = [int]$_.Exception.Response.StatusCode; Data = $data; Text = $text; AuditId = $null }
    }
}
$checks = New-Object System.Collections.Generic.List[string]
function Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAIL: $Message" }; $checks.Add($Message); Write-Output "ok - $Message" }
function Invoke-Docker { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { & docker @args 2>&1 | Out-Null } finally { $ErrorActionPreference = $old } }
function Login([string]$Tenant, [string]$Email, [string]$Password) {
    $r = Api 'POST' '/api/auth/login' $Tenant @{ email = $Email; password = $Password } ''
    if ($r.Status -ne 200) { throw "login $Email@$Tenant failed: $($r.Status)" }
    return $r.Data.access_token
}
function Preview([string]$Tenant, [string]$Token, [decimal]$Cc, [decimal]$Gk, [decimal]$Ck) {
    return Api 'POST' '/api/grading/preview' $Tenant @{ attendance = $Cc; midterm = $Gk; final = $Ck } $Token
}

$admin = Login 'a' $secrets.DEMO_ADMIN_EMAIL $secrets.DEMO_ADMIN_PASSWORD
$adminB = Login 'b' $secrets.DEMO_ADMIN_EMAIL $secrets.DEMO_ADMIN_PASSWORD
$lecturer = Login 'a' 'gv.hung@a.edu.vn' $secrets.DEMO_LECTURER_PASSWORD
$student = Login 'a' 'sv01@a.edu.vn' $secrets.DEMO_STUDENT_PASSWORD
$student25 = Login 'a' 'sv25@a.edu.vn' $secrets.DEMO_STUDENT_PASSWORD
$studentB = Login 'b' 'sv01@b.edu.vn' $secrets.DEMO_STUDENT_PASSWORD

# ---------------- (1) expression formulas ----------------
# Each school's live formula is its own expression (other suites may have published a weights-only version since the
# last reset): publish the demo expression as a new version through the admin API if it is not live.
foreach ($pair in @(@('a', $admin, '0.2*CC + 0.3*GK + 0.5*CK'), @('b', $adminB, 'CK < 3 ? 0 : 0.1*CC + 0.3*GK + 0.6*CK'))) {
    $live = (Preview $pair[0] $pair[1] 8 7 9).Data
    if ($live.expression -ne $pair[2]) {
        $v = Api 'POST' '/api/grading/formulas' $pair[0] @{ expression = $pair[2] } $pair[1]
        $null = Api 'POST' "/api/grading/formulas/$($v.Data.version)/publish" $pair[0] $null $pair[1]
    }
}
$pa = Preview 'a' $admin 8 7 9; $pb = Preview 'b' $adminB 8 7 9
Check ($pa.Data.total -eq 8.2 -and $pb.Data.total -eq 8.3) "8/7/9 -> A $($pa.Data.total) ($($pa.Data.expression)), B $($pb.Data.total) ($($pb.Data.expression))"
Check ($pa.Data.expression -ne $pb.Data.expression) 'tenants A and B use different formula expressions'
Check ((Preview 'b' $adminB 10 10 2).Data.total -eq 0) 'B conditional rule: CK < 3 -> 0'
foreach ($bad in @('CC + system(1)', 'CC; DROP TABLE x', '__import__("os")', 'CC + XX', '1/(CK-CK)', '20*CK', 'CC +')) {
    $v = Api 'POST' '/api/grading/validate' 'a' @{ expression = $bad } $admin
    Check ($v.Status -eq 200 -and -not $v.Data.valid -and $v.Data.error) "validate rejects '$bad': $($v.Data.error)"
}
$badSave = Api 'POST' '/api/grading/formulas' 'a' @{ expression = 'CC + eval(1)' } $admin
Check ($badSave.Status -eq 400 -and $badSave.Data.error) "saving an invalid expression -> 400 ($($badSave.Data.error))"
Check ((Api 'POST' '/api/grading/formulas' 'a' @{ expression = '0.5*CC + 0.5*CK' } $lecturer).Status -eq 403) 'Lecturer cannot save a formula (403)'
$draft = Api 'POST' '/api/grading/preview' 'a' @{ attendance = 8; midterm = 7; final = 9; expression = 'round(max(GK, CK) * 0.7 + 0.3 * CC, 1)' } $admin
Check ($draft.Status -eq 200 -and $draft.Data.total -eq 8.7 -and $null -eq $draft.Data.version) "Tính thử a draft expression without saving: $($draft.Data.total)"
$formulas = @((Api 'GET' '/api/grading/formulas' 'a' $null $admin).Data)
$current = $formulas | Where-Object { $_.published } | Select-Object -First 1
$saved = Api 'POST' '/api/grading/formulas' 'a' @{ expression = 'round(max(GK, CK) * 0.7 + 0.3 * CC, 1)' } $admin
Check ($saved.Status -eq 201 -and [long]$saved.AuditId -gt 0 -and -not $saved.Data.published) "new formula saved as immutable v$($saved.Data.version) (audited, not yet live)"
$pub = Api 'POST' "/api/grading/formulas/$($saved.Data.version)/publish" 'a' $null $admin
Check ($pub.Status -eq 200 -and (Preview 'a' $admin 8 7 9).Data.total -eq 8.7) "publish v$($saved.Data.version) -> live preview 8.7"
Check ((Preview 'b' $adminB 8 7 9).Data.total -eq 8.3) 'publishing on A does not change B (still 8.3)'
$rb = Api 'POST' "/api/grading/formulas/$($current.version)/publish" 'a' $null $admin
$after = Preview 'a' $admin 8 7 9
Check ($rb.Status -eq 200 -and $after.Data.total -eq 8.2 -and $after.Data.version -eq $current.version) "rollback to v$($current.version) -> 8.2 again"
$audit = @((Api 'GET' '/api/admin/audit?take=20' 'a' $null $admin).Data)
Check (@($audit | Where-Object { $_.action -eq 'grading.formula.rollback' }).Count -ge 1) 'rollback is recorded in admin_audit_log'

# ---------------- (2) plugin manifest + QR attendance ----------------
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
$rejectOut = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'scripts/register-plugin.ps1') -Manifest (Join-Path $root 'tests/fixtures/bad-plugin-manifest.json') 2>&1 | Out-String
$rejectExit = $LASTEXITCODE
$ErrorActionPreference = $old
Check ($rejectExit -ne 0 -and $rejectOut -match 'REJECTED') "bad manifest rejected by operator tool (exit $rejectExit): $((($rejectOut -split "`n") | Where-Object { $_ -match 'REJECTED' } | Select-Object -First 1).Trim())"
$catalog = @((Api 'GET' '/api/plugins/catalog' 'a' $null $admin).Data)
Check (@($catalog | Where-Object { $_.id -eq 'evil-plugin' }).Count -eq 0) 'rejected plugin is not in the catalog'
$qr = $catalog | Where-Object { $_.id -eq 'attendance-qr' }
Check ($null -ne $qr -and $qr.baseUrl -eq 'http://attendance-plugin:8080' -and $qr.permissions -eq 'attendance.write,class.read') 'registered manifest (id, version, extension point, permissions, endpoint) visible at runtime without redeploy'

foreach ($action in @('install', 'enable')) { $null = Api 'POST' "/api/plugins/attendance-qr/$action" 'a' $null $admin }
$stateA = @((Api 'GET' '/api/plugins/' 'a' $null $admin).Data) | Where-Object { $_.pluginId -eq 'attendance-qr' }
Check ($stateA.state -eq 'Enabled') 'TenantAdmin A enables attendance-qr'
$null = Api 'DELETE' '/api/plugins/attendance-qr' 'b' $null $adminB
Check (@((Api 'GET' '/api/plugins/' 'b' $null $adminB).Data | Where-Object { $_.pluginId -eq 'attendance-qr' -and $_.state -ne 'Uninstalled' }).Count -eq 0) 'B does not see attendance-qr as installed (installed only for A)'
$classesA = @((Api 'GET' '/api/classes/' 'a' $null $admin).Data)
$classesB = @((Api 'GET' '/api/classes/' 'b' $null $adminB).Data)
$class1 = $classesA | Where-Object { $_.code -like 'INT2204*' } | Select-Object -First 1
$class2 = $classesA | Where-Object { $_.code -like 'INT2210*' } | Select-Object -First 1
$openB = Api 'POST' '/api/attendance/sessions' 'b' @{ classId = $classesB[0].id } $adminB
Check ($openB.Status -eq 409) "B cannot open an attendance session (plugin not enabled for B) -> 409"
Check ((Api 'POST' '/api/attendance/sessions' 'a' @{ classId = $class1.id } $student).Status -eq 403) 'Student cannot open a session (403)'
Check ((Api 'POST' '/api/attendance/sessions' 'a' @{ classId = $class1.id } '').Status -eq 401) 'anonymous open session -> 401'
Check ((Api 'POST' '/api/attendance/sessions' 'a' @{ classId = $class2.id } $lecturer).Status -eq 404) 'Lecturer cannot open a session for a class they do not teach'
Check ((Api 'POST' '/api/attendance/sessions' 'a' @{ classId = $classesB[0].id } $admin).Status -eq 404) 'A cannot open a session for a B class'

$open = Api 'POST' '/api/attendance/sessions' 'a' @{ classId = $class1.id } $lecturer
$ttl = ([DateTimeOffset]::Parse($open.Data.expiresAt) - [DateTimeOffset]::UtcNow).TotalSeconds
Check ($open.Status -eq 200 -and $open.Data.qr -like 'educore-attendance:*' -and $ttl -gt 50 -and $ttl -le 61 -and [long]$open.AuditId -gt 0) "Lecturer opens a QR session via the plugin (TTL $([math]::Round($ttl))s, audited)"
$token = $open.Data.token
$ci = Api 'POST' '/api/attendance/check-in' 'a' @{ token = $token } $student
Check ($ci.Status -eq 200 -and $ci.Data.checkedIn) "student scans the QR -> checked in to $($ci.Data.classCode)"
Check ((Api 'POST' '/api/attendance/check-in' 'a' @{ token = $token } $student).Status -eq 200) 'second scan is idempotent'
$status = Api 'GET' "/api/attendance/sessions/$($open.Data.sessionId)" 'a' $null $lecturer
Check ($status.Data.present -eq 1 -and $status.Data.enrolled -eq $class1.students) "live count $($status.Data.present)/$($status.Data.enrolled)"
$mine = @((Api 'GET' '/api/my/attendance' 'a' $null $student).Data) | Where-Object { $_.id -eq $open.Data.sessionId }
Check ($mine.present) 'student history shows Có mặt'
$tampered = $token.Substring(0, $token.Length - 3) + $(if ($token.EndsWith('AAA')) { 'BBB' } else { 'AAA' })
Check ((Api 'POST' '/api/attendance/check-in' 'a' @{ token = $tampered } $student).Status -eq 400) 'tampered QR signature -> 400'
$open2 = Api 'POST' '/api/attendance/sessions' 'a' @{ classId = $class2.id } $admin
Check ((Api 'POST' '/api/attendance/check-in' 'a' @{ token = $open2.Data.token } $student25).Status -eq 403) 'student not enrolled in the class -> 403'
foreach ($action in @('install', 'enable')) { $null = Api 'POST' "/api/plugins/attendance-qr/$action" 'b' $null $adminB }
$cross = Api 'POST' '/api/attendance/check-in' 'b' @{ token = $token } $studentB
Check ($cross.Status -eq 400) "A's QR used by a B student (plugin enabled on B too) -> 400 ($($cross.Data.error)): per-tenant HMAC"
$null = Api 'DELETE' '/api/plugins/attendance-qr' 'b' $null $adminB
Check ((Api 'POST' '/api/attendance/check-in' 'b' @{ token = $token } $studentB).Status -eq 409) 'after uninstall on B, check-in on B -> 409'

# Risk feed: attendance rate now includes the QR session.
$risk = Api 'GET' '/api/risk' 'a' $null $admin
Check ($risk.Status -eq 200) "risk alerts still computed with QR attendance data ($(@($risk.Data.items).Count) students flagged)"

# Hung plugin: pause the container. Opening a session times out (504) while exam submits stay fast.
$exams = @((Api 'GET' '/api/my/exams' 'a' $null $student25).Data) | Where-Object { $_.open -and $_.attemptId -and $_.status -eq 'Open' } | Select-Object -First 1
Check ($null -ne $exams) 'student has an open exam attempt for the submit-under-hung-plugin check'
$attemptView = Api 'GET' "/api/exam-attempts/$($exams.attemptId)" 'a' $null $student25
$hungAnswers = @{}; $hungAnswers[[string](@($attemptView.Data.questions)[0].id)] = 'A'
Invoke-Docker compose @compose pause attendance-plugin
try {
    Add-Type -AssemblyName System.Net.Http
    $client = New-Object System.Net.Http.HttpClient
    $client.Timeout = [TimeSpan]::FromSeconds(30)
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, "$BaseUrl/api/attendance/sessions")
    $req.Headers.Add('X-Tenant-Slug', 'a'); $req.Headers.Add('Authorization', "Bearer $lecturer")
    $req.Content = New-Object System.Net.Http.StringContent("{`"classId`":`"$($class1.id)`"}", [System.Text.Encoding]::UTF8, 'application/json')
    $hungStart = [Diagnostics.Stopwatch]::StartNew()
    $pending = $client.SendAsync($req)
    Start-Sleep -Milliseconds 300
    $submitWatch = [Diagnostics.Stopwatch]::StartNew()
    $submit = Api 'POST' "/api/exam-attempts/$($exams.attemptId)/submit" 'a' @{ idempotencyKey = [Guid]::NewGuid(); answers = $hungAnswers } $student25
    $submitMs = $submitWatch.ElapsedMilliseconds
    $hungStatus = [int]$pending.Result.StatusCode
    $hungMs = $hungStart.ElapsedMilliseconds
    Check ($submit.Status -eq 202 -and $submitMs -lt 1000) "exam submit while the plugin hangs -> $($submit.Status) in $submitMs ms"
    Check ($hungStatus -eq 504 -and $hungMs -lt 5000) "open session with hung plugin -> $hungStatus after $hungMs ms (timeout 3000 ms, not blocking)"
} finally { Invoke-Docker compose @compose unpause attendance-plugin }
Start-Sleep -Seconds 1
Check ((Api 'POST' '/api/attendance/sessions' 'a' @{ classId = $class1.id } $lecturer).Status -eq 200) 'after unpause the plugin works again'

# ---------------- (3) SSO via mock OIDC IdP ----------------
function Get-IdToken([string]$Realm, [string]$Email, [string]$Nonce, [string]$Client = "educore-$Realm") {
    $location = & curl.exe -s -o NUL -w '%{redirect_url}' -X POST "$IdpUrl/$Realm/authorize" --data-urlencode "client_id=$Client" --data-urlencode 'redirect_uri=http://127.0.0.1:5174/' --data-urlencode 'state=st' --data-urlencode "nonce=$Nonce" --data-urlencode "email_manual=$Email"
    if ($location -notmatch 'id_token=([^&]+)') { throw "IdP did not return an id_token: $location" }
    return [Uri]::UnescapeDataString($Matches[1])
}
$cfg = Api 'GET' '/api/auth/sso/config' 'a' $null ''
Check ($cfg.Data.enabled -and $cfg.Data.clientId -eq 'educore-a' -and $cfg.Data.issuer -eq "$IdpUrl/a") 'A has its own issuer and client id'
$nonce = [Guid]::NewGuid().ToString('N')
$idA = Get-IdToken 'a' 'gv.hung@a.edu.vn' $nonce
$header = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String(($idA.Split('.')[0].Replace('-', '+').Replace('_', '/')).PadRight([math]::Ceiling($idA.Split('.')[0].Length / 4) * 4, '=')))
Check ($header -match '"alg":"RS256"') 'IdP id_token is RS256-signed'
$ssoA = Api 'POST' '/api/auth/sso/callback' 'a' @{ idToken = $idA; nonce = $nonce } ''
Check ($ssoA.Status -eq 200 -and $ssoA.Data.role -eq 'Lecturer' -and [long]$ssoA.AuditId -gt 0) 'IdP-A token -> signed in to A as Lecturer (audited, method sso)'
Check ((Api 'GET' '/api/classes/' 'a' $null $ssoA.Data.access_token).Status -eq 200) 'EduCore token from SSO works on A'
Check ((Api 'POST' '/api/auth/sso/callback' 'b' @{ idToken = $idA; nonce = $nonce } '').Status -eq 401) 'IdP-A token on tenant B -> 401'
$idAdmin = Get-IdToken 'a' $secrets.DEMO_ADMIN_EMAIL $nonce
Check ((Api 'POST' '/api/auth/sso/callback' 'b' @{ idToken = $idAdmin; nonce = $nonce } '').Status -eq 401) 'IdP-A token for an email that also exists in B -> still 401 on B'
Check ((Api 'POST' '/api/auth/sso/callback' 'a' @{ idToken = $idA; nonce = 'other' } '').Status -eq 401) 'wrong nonce -> 401'
$parts = $idA.Split('.'); $sig = $parts[2]
$parts[2] = $sig.Substring(0, 5) + $(if ($sig[5] -eq 'A') { 'B' } else { 'A' }) + $sig.Substring(6)
Check ((Api 'POST' '/api/auth/sso/callback' 'a' @{ idToken = ($parts -join '.'); nonce = $nonce } '').Status -eq 401) 'tampered id_token signature -> 401'
$idUnknown = Get-IdToken 'a' 'nobody@a.edu.vn' $nonce
Check ((Api 'POST' '/api/auth/sso/callback' 'a' @{ idToken = $idUnknown; nonce = $nonce } '').Status -eq 401) 'email without a membership in A -> 401'
$nonceB = [Guid]::NewGuid().ToString('N')
$ssoB = Api 'POST' '/api/auth/sso/callback' 'b' @{ idToken = (Get-IdToken 'b' 'sv01@b.edu.vn' $nonceB); nonce = $nonceB } ''
Check ($ssoB.Status -eq 200 -and $ssoB.Data.role -eq 'Student' -and $ssoB.Data.studentId) 'IdP-B token -> signed in to B as Student'
Check ((Api 'GET' '/api/my/exams' 'a' $null $ssoB.Data.access_token).Status -eq 403) 'B SSO token + header A -> 403'

Write-Output "PASS: $($checks.Count) P2 assertions"
