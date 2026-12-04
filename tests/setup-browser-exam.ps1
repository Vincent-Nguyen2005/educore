param([ValidateSet('a','b')][string]$Tenant = 'a')
$ErrorActionPreference = 'Stop'
$secrets = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $parts = $_ -split '=', 2
    if ($parts.Count -eq 2) { $secrets[$parts[0]] = $parts[1] }
}
function CallApi($path, $body, $token) {
    $headers = @{ 'X-Tenant-Slug' = $Tenant }
    if ($token) { $headers.Authorization = "Bearer $token" }
    $response = Invoke-RestMethod -Uri "http://127.0.0.1:8082$path" -Method Post -Headers $headers -ContentType 'application/json' -Body ($body | ConvertTo-Json -Compress -Depth 6)
    return $response
}
$admin = CallApi '/api/auth/login' @{ Email = $secrets.DEMO_ADMIN_EMAIL; Password = $secrets.DEMO_ADMIN_PASSWORD } ''
$unique = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$password = [Guid]::NewGuid().ToString('N')
$email = "browser-$unique@example.test"
$student = CallApi '/api/students/' @{ StudentNumber = "BROWSER-$unique"; FullName = 'Browser Recovery Test' } $admin.access_token
$null = CallApi '/api/student-accounts/' @{ StudentId = $student.id; Email = $email; Password = $password } $admin.access_token
$now = [DateTimeOffset]::UtcNow
$exam = CallApi '/api/exams/' @{ Title = "Browser test $unique"; OpensAt = $now.AddMinutes(-1).ToString('o'); ClosesAt = $now.AddMinutes(30).ToString('o') } $admin.access_token
$question = CallApi "/api/exams/$($exam.id)/questions" @{ Prompt = 'Browser recovery answer?' } $admin.access_token
$attempt = CallApi "/api/exams/$($exam.id)/attempts" @{ StudentId = $student.id } $admin.access_token
@{ tenant = $Tenant; email = $email; password = $password; attemptId = $attempt.id; questionId = $question.id } | ConvertTo-Json -Compress
