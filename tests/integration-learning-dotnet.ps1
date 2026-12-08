param([string]$BaseUrl = 'http://127.0.0.1:8082')
# P1 integration test: classes/enrolment, materials (tenant-scoped files), exams (create -> publish -> student submit ->
# worker auto-grade), assignments + async plagiarism check (incl. checker outage), gradebook + CSV, risk alerts.
# Requires scripts/reset-demo-data.ps1 to have run (demo tenants a/b). Rows it creates are removed by the next reset.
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
        return @{ Status = [int]$_.Exception.Response.StatusCode; Data = $null; Text = ''; AuditId = $null }
    }
}
$checks = New-Object System.Collections.Generic.List[string]
function Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "FAIL: $Message" }; $checks.Add($Message); Write-Output "ok - $Message" }
function Invoke-Docker { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { & docker compose @args 2>&1 | Out-Null } finally { $ErrorActionPreference = $old } }
function Get-DeadCount {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $lines = & docker compose @compose exec -T net-rabbit rabbitmqctl list_queues name messages 2>$null } finally { $ErrorActionPreference = $old }
    $line = $lines | Where-Object { $_ -match '^educore\.plagiarism\.dead\s' } | Select-Object -First 1
    if ($line) { return [int](($line -split '\s+')[1]) } else { return 0 }
}
function Login([string]$Tenant, [string]$Email, [string]$Password) {
    $r = Api 'POST' '/api/auth/login' $Tenant @{ email = $Email; password = $Password } ''
    if ($r.Status -ne 200) { throw "login $Email@$Tenant failed: $($r.Status)" }
    return $r.Data.access_token
}

foreach ($path in @('/api/classes/', '/api/exams/', '/api/risk', '/api/my/exams', '/api/my/classes', "/api/classes/$([Guid]::NewGuid())/gradebook")) {
    Check ((Api 'GET' $path 'a' $null '').Status -eq 401) "anonymous GET $path -> 401"
}
$admin = Login 'a' $secrets.DEMO_ADMIN_EMAIL $secrets.DEMO_ADMIN_PASSWORD
$adminB = Login 'b' $secrets.DEMO_ADMIN_EMAIL $secrets.DEMO_ADMIN_PASSWORD
$lecturer = Login 'a' 'gv.hung@a.edu.vn' $secrets.DEMO_LECTURER_PASSWORD
$student = Login 'a' 'sv01@a.edu.vn' $secrets.DEMO_STUDENT_PASSWORD
$studentB = Login 'b' 'sv01@b.edu.vn' $secrets.DEMO_STUDENT_PASSWORD

Check ((Api 'GET' '/api/classes/' 'a' $null $student).Status -eq 403) 'Student GET /api/classes -> 403'
Check ((Api 'GET' '/api/risk' 'a' $null $student).Status -eq 403) 'Student GET /api/risk -> 403'
Check ((Api 'POST' '/api/exams/' 'a' @{ title = 'x'; opensAt = (Get-Date).ToUniversalTime().ToString('o'); closesAt = (Get-Date).AddHours(1).ToUniversalTime().ToString('o') } $student).Status -eq 403) 'Student POST /api/exams -> 403'
Check ((Api 'GET' '/api/my/exams' 'a' $null $admin).Status -eq 403) 'TenantAdmin GET /api/my/exams -> 403'

$classesA = @((Api 'GET' '/api/classes/' 'a' $null $admin).Data)
$classesB = @((Api 'GET' '/api/classes/' 'b' $null $adminB).Data)
Check ($classesA.Count -ge 2 -and $classesB.Count -ge 2) 'A and B each list their own class sections'
Check (@($classesA | Where-Object { $classesB.id -contains $_.id }).Count -eq 0) 'class lists of A and B are disjoint'
$class1 = $classesA | Where-Object { $_.code -like 'INT2204*' } | Select-Object -First 1
$class2 = $classesA | Where-Object { $_.code -like 'INT2210*' } | Select-Object -First 1
$classB = $classesB[0]
Check ((Api 'GET' '/api/classes/' 'b' $null $admin).Status -eq 403) 'token A + header B on /api/classes -> 403'
Check ((Api 'GET' "/api/classes/$($classB.id)/gradebook" 'a' $null $admin).Status -eq 404) 'A cannot read the gradebook of a B class (RLS -> 404)'
Check ((Api 'GET' "/api/classes/$($classB.id)/students" 'a' $null $admin).Status -eq 404) 'A cannot read the roster of a B class'
Check ((Api 'POST' "/api/classes/$($classB.id)/enrollments" 'a' @{ studentIds = @([Guid]::NewGuid()) } $admin).Status -eq 404) 'A cannot enrol into a B class'
$lecturerClasses = @((Api 'GET' '/api/classes/' 'a' $null $lecturer).Data)
Check ($lecturerClasses.Count -eq 1 -and $lecturerClasses[0].id -eq $class1.id) 'Lecturer only sees the classes they teach'
Check ((Api 'POST' '/api/classes/' 'a' @{ courseId = $class1.courseId; semesterId = $class1.semesterId; code = 'X'; name = 'X' } $lecturer).Status -eq 403) 'Lecturer POST /api/classes -> 403'

# Class CRUD + enrolment (TenantAdmin), audited.
$code = "IT-$([Guid]::NewGuid().ToString('N').Substring(0, 6))"
$created = Api 'POST' '/api/classes/' 'a' @{ courseId = $class1.courseId; semesterId = $class1.semesterId; lecturerId = $class1.lecturerId; code = $code; name = 'Lớp kiểm thử' } $admin
Check ($created.Status -eq 201 -and [long]$created.AuditId -gt 0) 'TenantAdmin creates a class section (audited)'
$someStudents = @((Api 'GET' '/api/students/' 'a' $null $admin).Data | Select-Object -First 2)
$enrol = Api 'POST' "/api/classes/$($created.Data.id)/enrollments" 'a' @{ studentIds = @($someStudents.id) } $admin
Check ($enrol.Status -eq 200 -and $enrol.Data.added -eq 2 -and [long]$enrol.AuditId -gt 0) 'enrol two students (audited)'
Check ((Api 'POST' "/api/classes/$($created.Data.id)/enrollments" 'b' @{ studentIds = @($someStudents.id) } $adminB).Status -eq 404) 'B admin cannot enrol into the A class'
Check ((Api 'DELETE' "/api/classes/$($created.Data.id)/enrollments/$($someStudents[0].id)" 'a' $null $admin).Status -eq 204) 'remove an enrolment'
Check ((Api 'DELETE' "/api/classes/$($created.Data.id)" 'a' $null $admin).Status -eq 204) 'delete the class section'

# Materials: link by the class lecturer, upload by admin, tenant-scoped download.
$link = Api 'POST' "/api/classes/$($class1.id)/materials" 'a' @{ title = 'Video tuần 2'; kind = 'video'; url = 'https://video.a.edu.vn/int2204/tuan-02' } $lecturer
Check ($link.Status -eq 201 -and [long]$link.AuditId -gt 0) 'Lecturer adds a video link to own class (audited)'
Check ((Api 'POST' "/api/classes/$($class2.id)/materials" 'a' @{ title = 'x'; kind = 'link'; url = 'https://x.y' } $lecturer).Status -eq 404) 'Lecturer cannot add material to a class they do not teach'
$pdf = Join-Path ([System.IO.Path]::GetTempPath()) "educore-$([Guid]::NewGuid().ToString('N')).pdf"
[System.IO.File]::WriteAllText($pdf, "%PDF-1.4`n% EduCore tenant A material $([Guid]::NewGuid())`n%%EOF")
try {
    $upload = & curl.exe -s -w "`n%{http_code}" -X POST -H "X-Tenant-Slug: a" -H "Authorization: Bearer $admin" --form-string "title=Giáo trình PDF" -F "file=@$pdf;type=application/pdf" "$BaseUrl/api/classes/$($class1.id)/materials/upload"
    $uploadStatus = [int]($upload[-1]); $uploadBody = ($upload[0..($upload.Count - 2)] -join "`n") | ConvertFrom-Json
    Check ($uploadStatus -eq 201) 'TenantAdmin uploads a PDF (multipart)'
    $fileUrl = "/api/materials/$($uploadBody.id)/file"
    $download = Api 'GET' $fileUrl 'a' $null $student
    Check ($download.Status -eq 200 -and $download.Text -eq [System.IO.File]::ReadAllText($pdf)) 'enrolled student A downloads the file'
    Check ((Api 'GET' $fileUrl 'b' $null $adminB).Status -eq 404) 'tenant B admin cannot download the tenant A file (404)'
    Check ((Api 'GET' $fileUrl 'b' $null $admin).Status -eq 403) 'token A + header B on the file -> 403'
    Check ((Api 'GET' $fileUrl 'b' $null $studentB).Status -eq 404) 'tenant B student cannot download the tenant A file'
    $bigPath = "$pdf.big.pdf"; $fs = [System.IO.File]::Create($bigPath); $fs.SetLength(11MB); $fs.Close()
    $big = & curl.exe -s -o NUL -w "%{http_code}" -X POST -H "X-Tenant-Slug: a" -H "Authorization: Bearer $admin" --form-string "title=big" -F "file=@$bigPath" "$BaseUrl/api/classes/$($class1.id)/materials/upload"
    Check ([int]$big -eq 413) 'upload over 10 MB rejected with 413'
    Remove-Item $bigPath -ErrorAction SilentlyContinue
    $stored = docker compose --env-file (Join-Path $root '.env.dotnet') -f (Join-Path $root 'compose.dotnet.yaml') exec -T net-api sh -c "ls /data/materials/11111111-1111-4111-8111-111111111111/$($class1.id)/" 2>$null
    Check (($stored -join ' ') -match $uploadBody.id) 'file stored under /data/materials/<tenant_id>/<class_id>/'
} finally { Remove-Item $pdf -ErrorAction SilentlyContinue }

# Exam: lecturer creates -> adds MCQ -> publishes; student submits; the worker grades it.
$now = [DateTimeOffset]::UtcNow
$exam = Api 'POST' '/api/exams/' 'a' @{ title = "Kiểm tra nhanh $code"; classId = $class1.id; opensAt = $now.AddMinutes(-1).ToString('o'); closesAt = $now.AddHours(1).ToString('o'); durationMinutes = 15; published = $false } $lecturer
Check ($exam.Status -eq 201 -and -not $exam.Data.published -and [long]$exam.AuditId -gt 0) 'Lecturer creates a draft exam for own class (audited)'
Check ((Api 'POST' '/api/exams/' 'a' @{ title = 'x'; classId = $class2.id; opensAt = $now.ToString('o'); closesAt = $now.AddHours(1).ToString('o') } $lecturer).Status -eq 404) 'Lecturer cannot create an exam for another lecturer class'
$examId = $exam.Data.id
Check ((Api 'POST' "/api/exams/$examId/publish" 'a' $null $lecturer).Status -eq 409) 'publishing an exam without questions -> 409'
$q1 = Api 'POST' "/api/exams/$examId/questions" 'a' @{ prompt = 'Từ khóa kế thừa trong Java?'; options = @('implements', 'extends', 'super'); correctAnswer = 'B' } $lecturer
$q2 = Api 'POST' "/api/exams/$examId/questions" 'a' @{ prompt = 'Chọn các thành phần của lớp'; options = @('Thuộc tính', 'Gói', 'Phương thức'); correctAnswer = 'C,A' } $lecturer
Check ($q1.Status -eq 201 -and $q2.Status -eq 201 -and $q2.Data.multiple -and $q2.Data.correctAnswer -eq 'A,C') 'single- and multi-answer questions added (key normalised)'
Check ((Api 'POST' "/api/exams/$examId/questions" 'a' @{ prompt = 'bad'; options = @('x', 'y'); correctAnswer = 'D' } $lecturer).Status -eq 400) 'answer key outside the options -> 400'
Check ((Api 'GET' "/api/exams/$examId" 'b' $null $adminB).Status -eq 404) 'tenant B cannot read the tenant A exam'
$publish = Api 'POST' "/api/exams/$examId/publish" 'a' $null $lecturer
Check ($publish.Status -eq 200 -and $publish.Data.attemptsCreated -eq $class1.students -and [long]$publish.AuditId -gt 0) "publish opens one attempt per enrolled student ($($class1.students))"
$mine = @((Api 'GET' '/api/my/exams' 'a' $null $student).Data) | Where-Object { $_.examId -eq $examId }
Check ($null -ne $mine -and $mine.attemptId -and $mine.open) 'student sees the published exam with an attempt'
Check (@((Api 'GET' '/api/my/exams' 'b' $null $studentB).Data | Where-Object { $_.examId -eq $examId }).Count -eq 0) 'tenant B student does not see the tenant A exam'
$view = Api 'GET' "/api/exam-attempts/$($mine.attemptId)" 'a' $null $student
Check ($view.Status -eq 200 -and @($view.Data.questions).Count -eq 2 -and -not ($view.Text -match 'correctAnswer')) 'attempt view contains options but no answer key'
$answers = @{}; $answers[$q1.Data.id] = 'B'; $answers[$q2.Data.id] = 'A'
$submit = Api 'POST' "/api/exam-attempts/$($mine.attemptId)/submit" 'a' @{ idempotencyKey = [Guid]::NewGuid(); answers = $answers } $student
Check ($submit.Status -eq 202) 'student submit -> 202 receipt (existing outbox path)'
$graded = $null
for ($i = 0; $i -lt 30 -and -not $graded; $i++) {
    Start-Sleep -Milliseconds 700
    $graded = @((Api 'GET' "/api/exams/$examId/results" 'a' $null $lecturer).Data) | Where-Object { $_.attemptId -eq $mine.attemptId -and $null -ne $_.score }
}
Check ($graded -and [decimal]$graded.score -eq 1 -and [decimal]$graded.maxScore -eq 2) 'worker auto-grades: 1/2 (multi-answer needs the exact set)'
$book = Api 'GET' "/api/classes/$($class1.id)/gradebook" 'a' $null $lecturer
$row = @($book.Data.rows) | Where-Object { $_.studentNumber -eq '21020001' }
Check ($book.Data.formula.version -ge 1 -and [decimal]$row.examScores.$examId -eq 5) 'gradebook shows the exam score (5/10) and the formula version'

# Assignment + asynchronous plagiarism check.
$asg = Api 'POST' "/api/classes/$($class1.id)/assignments" 'a' @{ title = "Bài tập $code"; description = 'Kiểm thử'; dueAt = $now.AddDays(2).ToString('o') } $lecturer
Check ($asg.Status -eq 201 -and [long]$asg.AuditId -gt 0) 'Lecturer creates an assignment (audited)'
$t0 = Get-Date
$sub = Api 'POST' "/api/assignments/$($asg.Data.id)/submit" 'a' @{ content = "Bài làm ${code}: lập trình hướng đối tượng với đóng gói và kế thừa." } $student
Check ($sub.Status -eq 201 -and ((Get-Date) - $t0).TotalSeconds -lt 2) 'student assignment submit returns 201 immediately (check is queued)'
Check ((Api 'POST' "/api/assignments/$($asg.Data.id)/submit" 'b' @{ content = 'x' } $studentB).Status -eq 404) 'tenant B student cannot submit to the tenant A assignment'
$state = $null
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep 1
    $state = @((Api 'GET' "/api/assignments/$($asg.Data.id)/submissions" 'a' $null $lecturer).Data) | Select-Object -First 1
    if ($state.plagiarismStatus -in @('Done', 'Failed')) { break }
}
Check ($state.plagiarismStatus -eq 'Done' -and [decimal]$state.similarity -ge 0 -and [decimal]$state.similarity -le 100) "plagiarism result shown on the submission: $($state.similarity)% after $($state.plagiarismAttempts) call(s)"
Invoke-Docker @compose stop plagiarism-mock
try {
    $t0 = Get-Date
    $sub2 = Api 'POST' "/api/assignments/$($asg.Data.id)/submit" 'a' @{ content = "Nộp lại khi dịch vụ đạo văn bị lỗi $code" } $student
    Check ($sub2.Status -eq 201 -and ((Get-Date) - $t0).TotalSeconds -lt 2) 'checker down: student can still submit (201)'
    $down = $null
    for ($i = 0; $i -lt 20; $i++) { Start-Sleep 1; $down = @((Api 'GET' "/api/assignments/$($asg.Data.id)/submissions" 'a' $null $lecturer).Data)[0]; if ($down.plagiarismError) { break } }
    Check ($down.plagiarismStatus -in @('Checking', 'Failed') -and $down.plagiarismError) "checker down: retry recorded ($($down.plagiarismError))"
    $deadBefore = Get-DeadCount
    for ($i = 0; $i -lt 90; $i++) { Start-Sleep 1; $down = @((Api 'GET' "/api/assignments/$($asg.Data.id)/submissions" 'a' $null $lecturer).Data)[0]; if ($down.plagiarismStatus -eq 'Failed') { break } }
    Start-Sleep 1
    Check ($down.plagiarismStatus -eq 'Failed' -and $down.plagiarismAttempts -eq 4) "checker down: after $($down.plagiarismAttempts) attempts (timeout + retry) the submission is Failed"
    Check ((Get-DeadCount) -gt $deadBefore) 'checker down: job moved to the dead-letter queue educore.plagiarism.dead'

} finally { Invoke-Docker @compose start plagiarism-mock }

# Gradebook edit + CSV, risk rules.
$grade = Api 'PUT' "/api/classes/$($class1.id)/grades/$($row.studentId)" 'a' @{ attendance = 9; midterm = 7; final = 8 } $lecturer
Check ($grade.Status -eq 204 -and [long]$grade.AuditId -gt 0) 'Lecturer updates grade components (audited)'
Check ((Api 'PUT' "/api/classes/$($class2.id)/grades/$($row.studentId)" 'a' @{ attendance = 1 } $lecturer).Status -eq 404) 'Lecturer cannot grade another class'
Check ((Api 'PUT' "/api/classes/$($class1.id)/grades/$($row.studentId)" 'a' @{ attendance = 11 } $lecturer).Status -eq 400) 'grade outside 0..10 -> 400'
$csv = Api 'GET' "/api/classes/$($class1.id)/gradebook.csv" 'a' $null $lecturer
Check ($csv.Status -eq 200 -and $csv.Text -match 'công thức v\d+' -and $csv.Text -match '21020001') 'CSV export contains formula version and students'
$risk = Api 'GET' '/api/risk' 'a' $null $admin
Check ($risk.Status -eq 200 -and @($risk.Data.items).Count -gt 0 -and $risk.Data.rule.maxMissing -eq 2) "risk list returns $(@($risk.Data.items).Count) students with reasons (default rule)"
Check (@($risk.Data.items | Where-Object { $_.reasons -match 'Vắng' }).Count -gt 0 -and @($risk.Data.items | Where-Object { $_.reasons -match 'dự kiến' }).Count -gt 0) 'risk reasons include absence and projected score'
Check ((Api 'PUT' '/api/risk/rules' 'a' @{ minProjected = 5; maxAbsencePct = 20; maxMissing = 2 } $lecturer).Status -eq 403) 'Lecturer cannot change risk rules'
$rule = Api 'PUT' '/api/risk/rules' 'a' @{ minProjected = 5; maxAbsencePct = 20; maxMissing = 2 } $admin
Check ($rule.Status -eq 204 -and [long]$rule.AuditId -gt 0) 'TenantAdmin changes risk rules (audited)'
$riskB = Api 'GET' '/api/risk/rules' 'b' $null $adminB
Check ([decimal]$riskB.Data.minProjected -eq 4) 'tenant B rules unaffected by tenant A change'
Api 'PUT' '/api/risk/rules' 'a' @{ minProjected = 4; maxAbsencePct = 20; maxMissing = 2 } $admin | Out-Null
$dash = Api 'GET' '/api/admin/dashboard' 'a' $null $admin
Check ($dash.Data.riskStudents -gt 0) "dashboard card 'Sinh viên nguy cơ' = $($dash.Data.riskStudents)"
$audit = @((Api 'GET' '/api/admin/audit?take=200' 'a' $null $admin).Data)
foreach ($action in @('class.create', 'enrollment.add', 'material.create', 'material.upload', 'exam.create', 'exam.question.add', 'exam.publish', 'assignment.create', 'grade.update', 'risk.rules.update')) {
    Check (@($audit | Where-Object { $_.action -eq $action }).Count -gt 0) "audit log contains $action"
}
Write-Output "PASS: $($checks.Count) learning assertions"
