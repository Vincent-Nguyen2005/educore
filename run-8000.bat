@echo off
cd /d D:\Github\educore
docker info >nul 2>&1 || (echo Docker chua chay - hay mo Docker Desktop truoc. & pause & exit /b 1)

echo === 1. Khoi dong he thong ===
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\start-dotnet-stack.ps1

echo === 2. Chuyen sang 2 API + 2 worker ===
docker compose --env-file .env.dotnet -f compose.dotnet.yaml -f compose.scale.yaml up -d --scale net-api=2 --scale net-worker=2

echo === 3. Cho API san sang ===
set n=0
:wait
timeout /t 5 >nul
set /a n+=1
curl -s http://127.0.0.1:8082/health/ready | findstr /c:"ready" >nul && goto ready
if %n% geq 40 (echo API chua san sang sau 200 giay. & pause & exit /b 1)
goto wait
:ready

echo === 4. Lam nong (khong tinh) ===
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-load-dotnet.ps1 -Count 4000 -Seconds 5 -Tenant a

echo === 5. LUOT DO THAT: 8000 bai / 5 giay ===
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-load-dotnet.ps1 -Count 8000 -Seconds 5 -Tenant a

pause