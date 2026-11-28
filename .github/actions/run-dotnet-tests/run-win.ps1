Param(
  [string]$ProjectPath,
  [string]$ResultsDir,
  [string]$Configuration = "Release"
)

$ErrorActionPreference = 'Stop'

# 1️⃣  Multi-target first
$tfmRaw = dotnet msbuild $ProjectPath `
          -getProperty:TargetFrameworks -nologo -v:q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 2️⃣  Fallback to single-target
if ([string]::IsNullOrWhiteSpace($tfmRaw)) {
  $tfmRaw = dotnet msbuild $ProjectPath `
            -getProperty:TargetFramework -nologo -v:q
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if ([string]::IsNullOrWhiteSpace($tfmRaw)) {
  throw "Unable to determine target frameworks for $ProjectPath"
}

$tfms = $tfmRaw -split ';' |
        ForEach-Object { $_.Trim() } |
        Where-Object  { $_ } |
        Select-Object -Unique

Write-Host "📋 Target frameworks: $($tfms -join ', ')"

foreach ($tfm in $tfms) {
    Write-Host "🧪 $tfm ..."
    dotnet test --project $ProjectPath -c $Configuration -f $tfm --no-build `
        --report-trx --report-trx-filename "testResults-$tfm.trx" `
        --results-directory $ResultsDir `
        -- --timeout 10m --minimum-expected-tests 1
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
