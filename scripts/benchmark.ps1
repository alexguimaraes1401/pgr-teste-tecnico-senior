$ErrorActionPreference = 'Stop'
$NewApi = if ($env:API_BASE_URL) { $env:API_BASE_URL.TrimEnd('/') } else { 'http://localhost:3301' }
$LegacyApi = if ($env:LEGACY_API_BASE_URL) { $env:LEGACY_API_BASE_URL.TrimEnd('/') } else { 'http://localhost:3302' }
$parsed = 0
$Iterations = if ($env:BENCHMARK_ITERATIONS -and [int]::TryParse($env:BENCHMARK_ITERATIONS, [ref]$parsed)) { [Math]::Max(3, $parsed) } else { 10 }

& (Join-Path $PSScriptRoot 'compare.ps1')

$routes = @(
  @{ Name = 'reunioes'; New = "$NewApi/api/reunioes?pageSize=12"; Legacy = "$LegacyApi/api/reunioes" },
  @{ Name = 'dashboard'; New = "$NewApi/api/dashboard/1?pageSize=10&dias=10"; Legacy = "$LegacyApi/api/dashboard/1" },
  @{ Name = 'piaps'; New = "$NewApi/api/piaps?pageSize=12"; Legacy = "$LegacyApi/api/piaps" },
  @{ Name = 'escalonamentos'; New = "$NewApi/api/escalonamentos?pageSize=15"; Legacy = "$LegacyApi/api/escalonamentos" },
  @{ Name = 'resumo'; New = "$NewApi/api/reunioes/{0}/resumo"; Legacy = "$LegacyApi/api/reunioes/{0}/resumo" }
)

function Measure-Request([string]$Url) {
  $measurement = & curl.exe -sS --max-time 60 -o NUL -w '%{http_code} %{time_total}' $Url
  if ($LASTEXITCODE -ne 0) { throw "Falha ao consultar $Url" }
  $status, $seconds = $measurement -split ' ', 2
  if ($status -ne '200') { throw "HTTP $status ao consultar $Url" }
  [double]::Parse($seconds, [Globalization.CultureInfo]::InvariantCulture) * 1000
}

function Get-SortedMedian([double[]]$Samples) {
  $middle = [int][Math]::Floor($Samples.Count / 2)
  if ($Samples.Count % 2) { return $Samples[$middle] }
  return ($Samples[$middle - 1] + $Samples[$middle]) / 2
}

$results = foreach ($route in $routes) {
  1..2 | ForEach-Object {
    Measure-Request ($route.New -f $_) | Out-Null
    Measure-Request ($route.Legacy -f $_) | Out-Null
  }

  $newTimes = @()
  $legacyTimes = @()
  1..$Iterations | ForEach-Object {
    $meetingId = 1 + (($_ - 1) % 2)
    $newTimes += Measure-Request ($route.New -f $meetingId)
    $legacyTimes += Measure-Request ($route.Legacy -f $meetingId)
  }

  $sortedNew = @($newTimes | Sort-Object)
  $sortedLegacy = @($legacyTimes | Sort-Object)
  $newMedian = Get-SortedMedian $sortedNew
  $legacyMedian = Get-SortedMedian $sortedLegacy
  $p95Index = [Math]::Min($Iterations - 1, [Math]::Ceiling($Iterations * 0.95) - 1)
  [pscustomobject]@{
    route = $route.Name
    iterations = $Iterations
    newMedianMs = [Math]::Round($newMedian, 2)
    newP95Ms = [Math]::Round($sortedNew[$p95Index], 2)
    legacyMedianMs = [Math]::Round($legacyMedian, 2)
    legacyP95Ms = [Math]::Round($sortedLegacy[$p95Index], 2)
    medianImprovementPercent = [Math]::Round((1 - $newMedian / $legacyMedian) * 100, 2)
  }
}

$results | Format-Table -AutoSize
$results | ConvertTo-Json -Depth 5