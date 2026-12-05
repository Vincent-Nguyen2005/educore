param(
    [Parameter(Mandatory)][ValidateSet('Register','Approve','Revoke')][string]$Action,
    [string]$ManifestPath = 'plugins/notification/manifest.json'
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    if ($manifest.id -ne 'notification' -or $manifest.version -ne '1.0.0' -or
        $manifest.extensionPoint -ne 'submission.accepted' -or $manifest.endpointKey -ne 'notification' -or
        $manifest.permission -ne 'receipt.read' -or $manifest.minCoreVersion -ne 1 -or
        @($manifest.PSObject.Properties.Name).Count -ne 6) {
        throw 'Manifest is invalid or incompatible with the installed notification provider'
    }
    # Only a local operator with access to Docker/PostgreSQL admin can change the global catalog.
    # Every interpolated value above is now an exact allowlisted constant.
    $sql = switch ($Action) {
        Register { 'INSERT INTO public.plugin_catalog ("Id","Version","ExtensionPoint","EndpointKey","Permission","MinCoreVersion","Approved") VALUES (''notification'',''1.0.0'',''submission.accepted'',''notification'',''receipt.read'',1,false) ON CONFLICT ("Id") DO NOTHING RETURNING "Id";' }
        Approve  { 'UPDATE public.plugin_catalog SET "Approved"=true WHERE "Id"=''notification'' AND "Version"=''1.0.0'' AND "MinCoreVersion"<=1 RETURNING "Id";' }
        Revoke   { 'UPDATE public.plugin_catalog SET "Approved"=false WHERE "Id"=''notification'' RETURNING "Id";' }
    }
    $result = $sql | docker compose --env-file .env.dotnet -f compose.dotnet.yaml exec -T net-db psql -v ON_ERROR_STOP=1 -U postgres -d educore_net -tA
    if ($LASTEXITCODE -ne 0) { throw 'Catalog operation failed' }
    if ($Action -ne 'Register' -and ($result | Select-Object -First 1) -ne 'notification') { throw 'Catalog entry not found' }
    "PLUGIN_CATALOG $Action notification"
} finally { Pop-Location }
