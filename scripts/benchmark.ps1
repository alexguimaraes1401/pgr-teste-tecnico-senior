$ErrorActionPreference = 'Stop'
$NewApi = if ($env:API_BASE_URL) { $env:API_BASE_URL.TrimEnd('/') } else { 'http://localhost:3301' }
$LegacyApi = if ($env:LEGACY_API_BASE_URL) { $env:LEGACY_API_BASE_URL.TrimEnd('/') } else { 'http://localhost:3302' }
$Iterations = if ($env:BENCHMARK_ITERATIONS -and [int]::TryParse($env:BENCHMARK_ITERATIONS, [ref]$parsed)) { [Math]::Max(3, $parsed) } else { 10 }

& (Join-Path $PSScriptRoot 'compare.ps1')

$routes = @(
  @{ Name = 'reunioes'; New = "$NewApi/api/reunioes?pageSize=12"; Legacy = "$LegacyApi/api/reunioes" },
  @{ Name = 'dashboard'; New = "$NewApi/api/dashboard/1?pageSize=10&dias=10"; Legacy = "$LegacyApi/api/dashboard/1" },
  @{ Name = 'piaps'; New = "$NewApi/api/piaps?pageSize=12"; Legacy = "$LegacyApi/api/piaps" },
  @{ Name = 'escalonamentos'; New = "$NewApi/api/escalonamentos?pageSize=15"; Legacy = "$LegacyApi/api/escalonamentos" }
)

function Measure-Request([string]$Url) {
  $seconds = & curl.exe -sS -o NUL -w '%{time_total}' $Url
  if ($LASTEXITCODE -ne 0) { throw "Falha ao consultar $Url" }
  [double]::Parse($seconds, [Globalization.CultureInfo]::InvariantCulture) * 1000
}

$results = foreach ($route in $routes) {
  1..2 | ForEach-Object {
    Measure-Request $route.New | Out-Null
    Measure-Request $route.Legacy | Out-Null
  }

  $newTimes = @()
  $legacyTimes = @()
  1..$Iterations | ForEach-Object {
    $newTimes += Measure-Request $route.New
    $legacyTimes += Measure-Request $route.Legacy
  }

  $sortedNew = @($newTimes | Sort-Object)
  $sortedLegacy = @($legacyTimes | Sort-Object)
  $p95Index = [Math]::Min($Iterations - 1, [Math]::Ceiling($Iterations * 0.95) - 1)
  [pscustomobject]@{
    route = $route.Name
    iterations = $Iterations
    newMedianMs = [Math]::Round($sortedNew[[Math]::Floor($Iterations / 2)], 2)
    newP95Ms = [Math]::Round($sortedNew[$p95Index], 2)
    legacyMedianMs = [Math]::Round($sortedLegacy[[Math]::Floor($Iterations / 2)], 2)
    legacyP95Ms = [Math]::Round($sortedLegacy[$p95Index], 2)
    medianImprovementPercent = [Math]::Round((1 - ($sortedNew[[Math]::Floor($Iterations / 2)] / $sortedLegacy[[Math]::Floor($Iterations / 2)])) * 100, 2)
  }
}

$results | Format-Table -AutoSize
$results | ConvertTo-Json -Depth 5