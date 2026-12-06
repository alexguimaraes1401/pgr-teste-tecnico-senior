$ErrorActionPreference = 'Stop'
$BaseUrl = if ($env:API_BASE_URL) { $env:API_BASE_URL.TrimEnd('/') } else { 'http://localhost:3301' }

function Get-Page([string]$Path, $FirstPage) {
  if (-not $FirstPage.hasMore -or -not $FirstPage.nextCursor) {
    throw "A primeira página de $Path não retornou cursor apesar da massa de dados esperada."
  }

  $cursor = [System.Uri]::EscapeDataString($FirstPage.nextCursor)
  Invoke-RestMethod -Uri "$BaseUrl$Path`?pageSize=2&cursor=$cursor"
}

function Assert-AscendingContinuation([string]$Path) {
  $first = Invoke-RestMethod -Uri "$BaseUrl$Path`?pageSize=2"
  $next = Get-Page $Path $first
  if ($next.items[0].id -le $first.items[-1].id) {
    throw "Paginação de $Path repetiu ou retrocedeu IDs."
  }
}

function Assert-HttpStatus([string]$Path, [string]$ExpectedStatus) {
  $status = & curl.exe -sS -o NUL -w '%{http_code}' "$BaseUrl$Path"
  if ($LASTEXITCODE -ne 0 -or $status -ne $ExpectedStatus) {
    throw "$Path deveria retornar HTTP $ExpectedStatus, retornou $status."
  }
}

function Assert-KpiEffectiveValue($Kpi, [string]$Context) {
  $expected = if ($null -ne $Kpi.override_valor) { [double]$Kpi.override_valor } else { [double]$Kpi.real }
  if ([Math]::Abs(([double]$Kpi.valor_efetivo) - $expected) -gt 0.000001) {
    throw "${Context}: valor_efetivo não corresponde a override_valor ou real."
  }
  if ($Kpi.semaforo -notin @('VERDE', 'AMARELO', 'VERMELHO')) {
    throw "${Context}: semáforo inválido '$($Kpi.semaforo)'."
  }
}

Invoke-RestMethod -Uri "$BaseUrl/health" | Out-Null
Assert-AscendingContinuation '/api/reunioes'
Assert-AscendingContinuation '/api/piaps'
Assert-AscendingContinuation '/api/escalonamentos'

$filteredMeetings = Invoke-RestMethod -Uri "$BaseUrl/api/reunioes?plantaId=1&nivel=N1"
if (@($filteredMeetings.items | Where-Object { $_.planta_id -ne 1 -or $_.nivel -ne 'N1' }).Count -gt 0) {
  throw 'Os filtros plantaId e nivel retornaram reunião incompatível.'
}

$filteredEscalations = Invoke-RestMethod -Uri "$BaseUrl/api/escalonamentos?nivelOrigem=N1"
if (@($filteredEscalations.items | Where-Object { $_.nivel_origem -ne 'N1' }).Count -gt 0) {
  throw 'O filtro nivelOrigem retornou escalonamento incompatível.'
}

$top3 = Invoke-RestMethod -Uri "$BaseUrl/api/piaps?top3=sim&pageSize=10"
if (@($top3.items).Count -eq 0 -or @($top3.items | Where-Object { -not $_.top3 }).Count -gt 0) {
  throw 'O filtro top3=sim retornou um item sem prioridade top3.'
}

Assert-HttpStatus '/api/reunioes?pageSize=201' '400'
Assert-HttpStatus '/api/reunioes?nivel=N9' '400'
Assert-HttpStatus '/api/reunioes?turno=D' '400'
Assert-HttpStatus '/api/piaps?top3=talvez' '400'
Assert-HttpStatus '/api/piaps?status=%3Bdrop' '400'
Assert-HttpStatus '/api/dashboard/1?dias=31' '400'
Assert-HttpStatus '/api/dashboard/999999999' '404'
Assert-HttpStatus '/api/reunioes/0/resumo' '400'
Assert-HttpStatus '/api/reunioes/999999999/resumo' '404'
Assert-HttpStatus '/api/reunioes?pageSize=2&cursor=not-a-cursor' '400'

$cursorSource = Invoke-RestMethod -Uri "$BaseUrl/api/reunioes?pageSize=2"
$escapedCursor = [System.Uri]::EscapeDataString($cursorSource.nextCursor)
Assert-HttpStatus "/api/reunioes?pageSize=2&plantaId=1&cursor=$escapedCursor" '400'

$dashboardFirst = Invoke-RestMethod -Uri "$BaseUrl/api/dashboard/1?pageSize=2"
if ($dashboardFirst.items[0].kpis.Count -ne 4) {
  throw 'O dashboard deve retornar os quatro KPIs por snapshot.'
}
if (-not ($dashboardFirst.items[0].kpis[0].PSObject.Properties.Name -contains 'real') -or
    -not ($dashboardFirst.items[0].kpis[0].PSObject.Properties.Name -contains 'valor_efetivo')) {
  throw 'O dashboard deve expor real e valor_efetivo nos KPIs.'
}
foreach ($kpi in $dashboardFirst.items[0].kpis) {
  Assert-KpiEffectiveValue $kpi "Dashboard snapshot $($dashboardFirst.items[0].id), indicador $($kpi.indicador_id)"
}
$dashboardNext = Get-Page '/api/dashboard/1' $dashboardFirst
$last = $dashboardFirst.items[-1]
$next = $dashboardNext.items[0]
if ($next.periodo -gt $last.periodo -or ($next.periodo -eq $last.periodo -and $next.id -ge $last.id)) {
  throw 'A paginação do dashboard repetiu ou retrocedeu snapshots.'
}

$meetingSummary = Invoke-RestMethod -Uri "$BaseUrl/api/reunioes/1/resumo"
if (@($meetingSummary.indicadores).Count -eq 0 -or
    -not ($meetingSummary.indicadores[0].PSObject.Properties.Name -contains 'meta')) {
  throw 'O resumo da reunião deve expor a meta dos indicadores.'
}
foreach ($kpi in $meetingSummary.indicadores) {
  if (-not ($kpi.PSObject.Properties.Name -contains 'tipo_periodo')) {
    throw 'O resumo da reunião deve expor tipo_periodo nos indicadores.'
  }
  Assert-KpiEffectiveValue $kpi "Resumo reunião 1, indicador $($kpi.indicador_id)"
}

$singleSnapshot = Invoke-RestMethod -Uri "$BaseUrl/api/dashboard/1?pageSize=10&dias=1"
if ($singleSnapshot.items.Count -ne 1 -or $singleSnapshot.hasMore -or $singleSnapshot.nextCursor) {
  throw 'dias=1 deve limitar o dashboard a um snapshot sem próxima página.'
}

$swagger = Invoke-RestMethod -Uri "$BaseUrl/swagger/v1/swagger.json"
if (-not $swagger.paths.'/api/reunioes' -or -not $swagger.paths.'/api/dashboard/{plantaId}') {
  throw 'Swagger não publicou os endpoints esperados.'
}

try {
  Invoke-WebRequest -Uri "$BaseUrl/api/reunioes/999999999/resumo" | Out-Null
  throw 'O resumo de reunião inexistente deveria retornar 404.'
}
catch {
  $statusCode = [int]$_.Exception.Response.StatusCode
  if ($statusCode -ne 404) { throw }
}

Write-Host 'Smoke checks concluídos: filtros, paginação, erros 400/404, KPIs, Swagger e resumo.'