$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$Port = if ($env:PGR_DB_PORT) { $env:PGR_DB_PORT } else { '55432' }
$Compose = Join-Path $Root 'docker-compose.yml'

function Assert-ExitCode([string]$Step) {
  if ($LASTEXITCODE -ne 0) { throw "$Step falhou (código $LASTEXITCODE)" }
}

# ProcessStartInfo compatível com PowerShell 5.1/7 no Windows/Linux sem depender da propriedade ArgumentList
function Invoke-DockerInput([string]$File, [string[]]$Arguments, [string]$Step) {
  $dockerCmd = Get-Command docker -ErrorAction Stop
  $start = New-Object System.Diagnostics.ProcessStartInfo
  $start.FileName = $dockerCmd.Source
  $start.UseShellExecute = $false
  $start.RedirectStandardInput = $true
  $start.RedirectStandardOutput = $false
  $start.RedirectStandardError = $false

  # Compatibilidade PS 5.1: monta Arguments como string escapada
  $escapedArgs = $Arguments | ForEach-Object {
    if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
  }
  $start.Arguments = [string]::Join(' ', $escapedArgs)

  $process = [System.Diagnostics.Process]::Start($start)
  try {
    $source = [System.IO.File]::OpenRead($File)
    try { $source.CopyTo($process.StandardInput.BaseStream) }
    finally { $source.Dispose(); $process.StandardInput.Close() }
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "$Step falhou (código $($process.ExitCode))" }
  }
  finally { $process.Dispose() }
}

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Docker não encontrado' }
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw 'Node não encontrado' }
$Seed = if ($env:SEED) { $env:SEED } else { '20261130' }
node (Join-Path $Root 'scripts/gerar-dados.js') $Seed
Assert-ExitCode 'Geração de dados'

docker compose -f $Compose up -d pgr-postgres
Assert-ExitCode 'Inicialização do PostgreSQL'

$ready = $false
for ($i = 0; $i -lt 40; $i++) {
  docker compose -f $Compose exec -T pgr-postgres pg_isready -U pgr_dev -d pgr_teste *> $null
  if ($LASTEXITCODE -eq 0) { $ready = $true; break }
  Start-Sleep -Seconds 2
}
if (-not $ready) { throw 'PostgreSQL não ficou disponível' }

$psql = @('compose','-f',$Compose,'exec','-T','pgr-postgres','psql','-v','ON_ERROR_STOP=1','-U','pgr_dev','-d','pgr_teste')
Invoke-DockerInput (Join-Path $Root 'sql/schema.sql') $psql 'Schema'

docker @psql -c 'TRUNCATE TABLE comentario,escalonamento,piap,plano_acao,dashboard_snapshot,meta_indicador,indicador_valor,reuniao_pilar,reuniao_usuario,reuniao,pilar,indicador,pessoa,planta RESTART IDENTITY CASCADE;'
Assert-ExitCode 'Limpeza anterior'

$specs = @(
  @('planta','id,nome,codigo,ativa'),
  @('pessoa','id,nome,email,cargo,planta_id'),
  @('pilar','id,descricao,ordem'),
  @('indicador','id,nome,unidade,meta,limite_verde,limite_amarelo'),
  @('reuniao','id,planta_id,nivel,data_reuniao,dia_semana,inicio,fim,status,campo_timer_segundos,resumo_texto'),
  @('reuniao_usuario','reuniao_id,pessoa_id,presente,papel'),
  @('reuniao_pilar','reuniao_id,pilar_id,timer_segundos,observacao'),
  @('indicador_valor','id,planta_id,reuniao_id,indicador_id,periodo,real,acumulado,override_valor,origem,payload'),
  @('meta_indicador','id,planta_id,indicador_id,periodo,valor,tipo_periodo'),
  @('dashboard_snapshot','id,planta_id,periodo,delay,speed_loss,waste,oee,kpi_json,recalculado'),
  @('plano_acao','id,reuniao_id,planta_id,dono_id,descricao,prazo,status,semaforo,concluido'),
  @('piap','id,planta_id,reuniao_id,criado_por,problema,impacto,acao_imediata,top3,go_and_see,suporte_solicitado,status,criado_em'),
  @('escalonamento','id,piap_id,nivel_origem,nivel_destino,campo_escalonado_id,motivo,criado_em'),
  @('comentario','id,entidade_tipo,entidade_id,pessoa_id,texto,criado_em')
)

foreach ($spec in $specs) {
  $table = $spec[0]; $columns = $spec[1]
  Invoke-DockerInput (Join-Path $Root "sql/dados/$table.csv") ($psql + @('-c',"COPY $table($columns) FROM STDIN WITH (FORMAT csv, HEADER true, NULL '');")) "Carga de $table"
}

Write-Host "Carga concluída na porta $Port"
