param([string]$ReferenceImage)

$ErrorActionPreference = 'Stop'
$project = 'pgr-contract-' + [Guid]::NewGuid().ToString('N')
$composeFile = Join-Path $PSScriptRoot '../compose.yaml'
$previousApiPort = $env:API_PORT
$previousDbPort = $env:PGR_DB_PORT

function Invoke-Compose {
  & docker compose -f $composeFile -p $project @args
  if ($LASTEXITCODE -ne 0) { throw "Compose failed: $($args[0])" }
}

try {
  $env:API_PORT = '0'
  $env:PGR_DB_PORT = '0'
  if ($ReferenceImage) {
    docker tag $ReferenceImage "${project}-api:latest"
    if ($LASTEXITCODE -ne 0) { throw 'Reference image not available locally' }
    Invoke-Compose up --no-build --wait api
  } else {
    Invoke-Compose up --build --wait api
  }
  $port = (Invoke-Compose port api 8080).Split(':')[-1]
  $base = "http://127.0.0.1:$port/api"
  $fixture = @'
BEGIN;
UPDATE reuniao SET resumo_texto = '[]' WHERE id = 1;
DELETE FROM comentario WHERE entidade_tipo = 'PIAP' AND entidade_id = (SELECT min(id) FROM piap);
INSERT INTO reuniao (id, planta_id, nivel, data_reuniao) VALUES (9000001, 1, 'N1', '2099-01-01');
INSERT INTO indicador (id, nome, meta, limite_verde, limite_amarelo) VALUES
  (9001, 'OEE', 80, 85, 75), (9002, 'Delay', 12, 5, 10);
INSERT INTO meta_indicador (id, planta_id, indicador_id, periodo, valor, tipo_periodo) VALUES
  (9000001, 1, 9001, '2099-01-01', '70', 'MES'),
  (9000002, 1, 9001, '2099-01-01', '87', 'DIA'), (9000003, 1, 9002, '2099-01-01', '6', 'DIA');
INSERT INTO indicador_valor (id, planta_id, reuniao_id, indicador_id, periodo, real, override_valor) VALUES
  (9000011, 1, 9000001, 9001, '2099-01-01', 90, NULL), (9000012, 1, 9000001, 9002, '2099-01-01', 15, '7,5');
COMMIT;
'@
  $fixture | docker compose -f $composeFile -p $project exec -T database sh -c 'exec psql -U $POSTGRES_USER -d $POSTGRES_DB -v ON_ERROR_STOP=1'
  if ($LASTEXITCODE -ne 0) { throw 'Could not prepare the contract fixture' }
  $meeting = (Invoke-RestMethod "$base/reunioes/1/resumo").reuniao
  $first = Invoke-RestMethod "$base/piaps?pageSize=1"
  $cursor = $first.nextCursor
  if (!$first.hasMore -or !$cursor -or $first.items.Count -ne 1) { throw 'Invalid first PIAP page' }
  $next = Invoke-RestMethod "$base/piaps?pageSize=1&cursor=$cursor"
  $foreignStatus = & curl.exe -sS -o NUL -w '%{http_code}' "$base/escalonamentos?pageSize=1&cursor=$cursor"
  $errorsFound = @()
  if ($meeting.resumo_texto -isnot [string] -or $meeting.resumo_texto -cne '[]') { $errorsFound += 'resumo_texto must be the string []' }
  if ($meeting.id -ne 1 -or $next.items.Count -ne 1 -or $next.items[0].id -le $first.items[0].id) { $errorsFound += 'Invalid meeting or PIAP continuation' }
  if ($first.items[0].comentarios -isnot [array] -or $first.items[0].comentarios.Count -ne 0) { $errorsFound += 'comentarios must be an empty array' }
  if ($foreignStatus -ne '400') { $errorsFound += "Foreign cursor returned HTTP $foreignStatus instead of 400" }
  if ($errorsFound.Count) { throw ($errorsFound -join '; ') }
  Write-Host 'HTTP text, JSON and cursor contracts passed.'
  $metrics = (Invoke-RestMethod "$base/reunioes/9000001/resumo").indicadores
  $oee = @($metrics | Where-Object id -eq 9000011)
  $delay = @($metrics | Where-Object id -eq 9000012)
  if ($metrics.Count -ne 2 -or $oee.Count -ne 1 -or $delay.Count -ne 1) { throw 'Unexpected measurement IDs in meeting summary' }
  if ($oee[0].indicador_id -ne 9001 -or $oee[0].meta -ne 87 -or $oee[0].real -ne 90 -or $null -ne $oee[0].override_valor -or $oee[0].valor_efetivo -ne 90 -or $oee[0].semaforo -cne 'VERDE') { throw 'Unexpected OEE values for measurement 9000011' }
  if ($delay[0].indicador_id -ne 9002 -or $delay[0].meta -ne 6 -or $delay[0].real -ne 15 -or $delay[0].override_valor -ne 7.5 -or $delay[0].valor_efetivo -ne 7.5 -or $delay[0].semaforo -cne 'AMARELO') { throw 'Unexpected Delay values for measurement 9000012' }
  Write-Host 'Meeting KPI contracts passed: OEE 90/87 VERDE; Delay 7.5/6 AMARELO.'
} catch {
  Invoke-Compose logs --tail 60 api
  throw
} finally {
  try { Invoke-Compose down -v --rmi local } finally {
    $env:API_PORT = $previousApiPort
    $env:PGR_DB_PORT = $previousDbPort
  }
}