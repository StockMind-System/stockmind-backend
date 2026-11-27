[CmdletBinding()]
param([switch]$PrepararDemo)

$ErrorActionPreference = 'Stop'
$backendRoot = Split-Path $PSScriptRoot -Parent
$capstoneRoot = Split-Path $backendRoot -Parent
$frontendRoot = Join-Path $capstoneRoot 'stockmind-frontend'
$analyticsRoot = Join-Path $capstoneRoot 'stockmind-analytics'
$evidenceRoot = Join-Path $analyticsRoot 'documentacion_TC\entrega_final_2026_11_11\anexos\validacion_actual'
$runRoot = Join-Path $evidenceRoot ('ejecucion_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
$checks = [System.Collections.Generic.List[object]]::new()
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
$outputRoot = Join-Path $runRoot 'bin\'

function Invoke-ValidationStep {
    param([string]$Name, [string]$Directory, [scriptblock]$Action)
    $started = (Get-Date).ToUniversalTime().ToString('o')
    $logPath = Join-Path $runRoot ($Name + '.log')
    Write-Host "Comprobando: $Name"
    Push-Location $Directory
    try {
        $global:LASTEXITCODE = 0
        & $Action 2>&1 | Tee-Object -FilePath $logPath | Out-Host
        $code = $LASTEXITCODE
        if ($null -eq $code) { $code = 0 }
        $checks.Add([pscustomobject]@{ name=$Name; startedUtc=$started; exitCode=$code; passed=($code -eq 0); log=(Split-Path $logPath -Leaf) })
    } catch {
        $_ | Out-String | Add-Content -LiteralPath $logPath
        $checks.Add([pscustomobject]@{ name=$Name; startedUtc=$started; exitCode=1; passed=$false; log=(Split-Path $logPath -Leaf) })
        Write-Warning "No se completo $Name. Revisa su registro."
    } finally { Pop-Location }
}

# Optional, authorized demo-data repair. It uses the application's guarded,
# audited initializer and never recreates the operational database.
if ($PrepararDemo) {
    $previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    try {
        Invoke-ValidationStep 'preparacion_demo' $backendRoot {
            dotnet run --project src/StockMind.API --no-launch-profile --no-restore --disable-build-servers `
                -p:BuildInParallel=false -p:UseSharedCompilation=false -p:BaseOutputPath=$outputRoot `
                -- --DemoData:RepairOnly=true
        }
    } finally { $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment }
}

# The integration fixture creates and removes only randomly named
# stockmind_regression_* databases; it does not test against stockmind itself.
Invoke-ValidationStep 'backend_vstest' $backendRoot {
    dotnet test StockMind.sln --no-restore --disable-build-servers -m:1 `
        -p:BuildInParallel=false -p:UseSharedCompilation=false -p:BaseOutputPath=$outputRoot `
        --logger trx --results-directory $runRoot --verbosity minimal
}
Invoke-ValidationStep 'frontend_compilacion' $frontendRoot { npm.cmd run check }
Invoke-ValidationStep 'frontend_pruebas' $frontendRoot { npm.cmd test }
Invoke-ValidationStep 'analytics_pruebas' $analyticsRoot {
    $analyticsPython = Join-Path $analyticsRoot '.venv\Scripts\python.exe'
    $junitPath = Join-Path $runRoot 'analytics_pytest.xml'
    & $analyticsPython -m pytest -q "--junitxml=$junitPath"
}

$sources = foreach ($project in @('stockmind-backend','stockmind-frontend','stockmind-analytics')) {
    $projectRoot = Join-Path $capstoneRoot $project
    $roots = if ($project -eq 'stockmind-analytics') { @('app','tests') } else { @('src','tests') }
    foreach ($relative in $roots) {
        $directory = Join-Path $projectRoot $relative
        if (Test-Path -LiteralPath $directory) {
            Get-ChildItem -LiteralPath $directory -File -Recurse |
                Where-Object { $_.FullName -notmatch '[\\/](bin|obj|__pycache__|node_modules)[\\/]' } |
                ForEach-Object {
                    [pscustomobject]@{file=$_.FullName.Substring($capstoneRoot.Length+1); sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
                }
        }
    }
}
$trxCounts = @(Get-ChildItem -LiteralPath $runRoot -Filter '*.trx' -File | ForEach-Object {
    [xml]$trx = Get-Content -LiteralPath $_.FullName -Raw
    $counter = $trx.SelectSingleNode("//*[local-name()='Counters']")
    [pscustomobject]@{file=$_.Name; total=[int]$counter.total; executed=[int]$counter.executed; passed=[int]$counter.passed; failed=[int]$counter.failed; notExecuted=[int]$counter.notExecuted}
})
$vstestComplete = $trxCounts.Count -ge 2 -and @($trxCounts | Where-Object {
    $_.total -lt 1 -or $_.executed -ne $_.total -or $_.passed -ne $_.total -or $_.failed -ne 0 -or $_.notExecuted -ne 0
}).Count -eq 0
$analyticsComplete = $false
$analyticsXmlPath = Join-Path $runRoot 'analytics_pytest.xml'
if (Test-Path -LiteralPath $analyticsXmlPath) {
    [xml]$analyticsXml = Get-Content -LiteralPath $analyticsXmlPath -Raw
    $analyticsSuites = @($analyticsXml.SelectNodes("//*[local-name()='testsuite']"))
    $analyticsComplete = $analyticsSuites.Count -gt 0 -and @($analyticsSuites | Where-Object {
        [int]$_.tests -lt 1 -or [int]$_.failures -gt 0 -or [int]$_.errors -gt 0 -or [int]$_.skipped -gt 0
    }).Count -eq 0
}
$suitePassed = @($checks | Where-Object { -not $_.passed }).Count -eq 0 -and $vstestComplete -and $analyticsComplete
$summary = [ordered]@{
    generatedUtc=(Get-Date).ToUniversalTime().ToString('o')
    scope='Version actual: pruebas automatizadas; la aceptacion funcional y visual se acredita por separado'
    automaticChecksPassed=$suitePassed
    functionalAcceptance100=$false
    functionalAcceptanceReason='Completar y conservar los recorridos funcionales por rol sobre la misma version; pruebas aprobadas no equivalen por si solas a 100% de funcionalidad.'
    checks=$checks.ToArray()
    vstest=$trxCounts
    vstestComplete=$vstestComplete
    analyticsComplete=$analyticsComplete
    sources=@($sources)
}
$summary | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath (Join-Path $runRoot 'estado_validacion.json') -Encoding UTF8
Write-Host "Evidencias guardadas en: $runRoot"
if (-not $suitePassed) { throw 'Hay comprobaciones fallidas o bloqueadas. El cierre al 100% no se declara.' }
Write-Host 'Pruebas automatizadas aprobadas. Falta cotejar la aceptacion funcional y visual de esta misma version.'
