$ErrorActionPreference = 'Stop'
$NewApi = if ($env:API_BASE_URL) { $env:API_BASE_URL.TrimEnd('/') } else { 'http://localhost:3301' }
$LegacyApi = if ($env:LEGACY_API_BASE_URL) { $env:LEGACY_API_BASE_URL.TrimEnd('/') } else { 'http://localhost:3302' }

function Assert-SameIds([string]$Name, $LegacyItems, $NewItems) {
  $legacyIds = @($LegacyItems | ForEach-Object { [string]$_.id })
  $newIds = @($NewItems | ForEach-Object { [string]$_.id })
  if (($legacyIds -join ',') -ne ($newIds -join ',')) {
    throw "A primeira página de $Name diverge: legado=[$($legacyIds -join ',')] nova=[$($newIds -join ',')]."
  }
  Write-Host "$Name`: $($newIds.Count) IDs correspondem."
}

function Assert-SameFields {
  param(
    [string]$Name,
    [object[]]$LegacyItems,
    [object[]]$NewItems,
    [string[]]$Fields,
    [string]$KeyField = 'id'
  )

  $comparedItems = 0
  foreach ($legacyItem in $LegacyItems) {
    $itemId = [string]$legacyItem.$KeyField
    $newItem = $NewItems | Where-Object { [string]$_.$KeyField -eq $itemId } | Select-Object -First 1
    if (-not $newItem) { continue }
    $comparedItems++

    foreach ($field in $Fields) {
      $legacyValue = $legacyItem.$field
      $newValue = $newItem.$field
      if ($null -eq $legacyValue -and $null -eq $newValue) { continue }
      if ($null -eq $legacyValue -or $null -eq $newValue) {
        throw "$Name.$field diverge para $KeyField=${itemId}: legado=$legacyValue nova=$newValue."
      }

      if ($legacyValue -is [bool] -or $newValue -is [bool]) {
        $matches = ([bool]$legacyValue -eq [bool]$newValue)
      }
      elseif ($legacyValue -is [ValueType] -and $newValue -is [ValueType]) {
        $matches = [Math]::Abs(([double]$legacyValue) - ([double]$newValue)) -le 0.000001
      }
      else {
        $matches = ([string]$legacyValue -ceq [string]$newValue)
      }

      if (-not $matches) {
        throw "$Name.$field diverge para $KeyField=${itemId}: legado=$legacyValue nova=$newValue."
      }
    }
  }

  if ($comparedItems -eq 0) {
    Write-Warning "Nenhum registro comparável para $Name usando $KeyField."
  }
  else {
    Write-Host "$comparedItems registros de $Name tiveram conteúdo comparado."
  }
}

function Assert-SameMeetingKpis($LegacyIndicators, $NewIndicators) {
  Assert-SameFields -Name 'KPIs do resumo' -LegacyItems $LegacyIndicators -NewItems $NewIndicators -Fields @('real', 'acumulado', 'override_valor', 'valor_efetivo', 'origem')
}

function Assert-SameDashboardKpis($LegacySnapshots, $NewSnapshots) {
  $numericFields = @('real', 'acumulado', 'override_valor', 'valor_efetivo', 'meta')
  $textFields = @('tipo_periodo', 'origem', 'semaforo')
  $comparedMeasurements = 0

  foreach ($legacySnapshot in $LegacySnapshots) {
    $newSnapshot = $NewSnapshots | Where-Object { $_.id -eq $legacySnapshot.id } | Select-Object -First 1
    foreach ($legacyKpi in $legacySnapshot.kpis) {
      $newKpi = $newSnapshot.kpis | Where-Object { $_.medicao_id -eq $legacyKpi.medicao_id } | Select-Object -First 1
      if (-not $newKpi) { continue }
      $comparedMeasurements++

      foreach ($field in $numericFields) {
        $legacyValue = $legacyKpi.$field
        $newValue = $newKpi.$field
        if ($null -eq $legacyValue -and $null -eq $newValue) { continue }
        if ($null -eq $legacyValue -or $null -eq $newValue -or [Math]::Abs(([double]$legacyValue) - ([double]$newValue)) -gt 0.000001) {
          throw "KPI $field diverge no snapshot $($legacySnapshot.id), indicador $($legacyKpi.indicador_id): legado=$legacyValue nova=$newValue."
        }
      }

      foreach ($field in $textFields) {
        if ([string]$legacyKpi.$field -ne [string]$newKpi.$field) {
          throw "KPI $field diverge no snapshot $($legacySnapshot.id), indicador $($legacyKpi.indicador_id): legado=$($legacyKpi.$field) nova=$($newKpi.$field)."
        }
      }
    }
  }

  if ($comparedMeasurements -eq 0) {
    Write-Warning 'Nenhuma medição é compartilhada pelas respostas; a referência limita a consulta a oito medições sem ordenação.'
  }
  else {
    Write-Host "$comparedMeasurements medições compartilhadas tiveram valores KPI correspondentes. A seleção da medição mais recente é validada separadamente da consulta legada, que limita oito linhas sem ordenação."
  }
}

$legacyMeetings = Invoke-RestMethod -Uri "$LegacyApi/api/reunioes"
$newMeetings = Invoke-RestMethod -Uri "$NewApi/api/reunioes?pageSize=12"
Assert-SameIds 'reuniões' $legacyMeetings.itens $newMeetings.items
Assert-SameFields -Name 'reuniões' -LegacyItems $legacyMeetings.itens -NewItems $newMeetings.items -Fields @('planta_id', 'nivel', 'status', 'campo_timer_segundos', 'total_participantes', 'total_presentes', 'total_piaps', 'total_planos_abertos')

$legacyDashboard = Invoke-RestMethod -Uri "$LegacyApi/api/dashboard/1"
$newDashboard = Invoke-RestMethod -Uri "$NewApi/api/dashboard/1?pageSize=10&dias=10"
Assert-SameIds 'dashboard' $legacyDashboard.snapshots $newDashboard.items
Assert-SameFields -Name 'snapshots do dashboard' -LegacyItems $legacyDashboard.snapshots -NewItems $newDashboard.items -Fields @('planta_id', 'periodo', 'delay', 'speed_loss', 'waste', 'oee', 'tendencia', 'recalculado')
Assert-SameDashboardKpis $legacyDashboard.snapshots $newDashboard.items

$legacyPiaps = Invoke-RestMethod -Uri "$LegacyApi/api/piaps"
$newPiaps = Invoke-RestMethod -Uri "$NewApi/api/piaps?pageSize=12"
Assert-SameIds 'PIAPS' $legacyPiaps.itens $newPiaps.items
Assert-SameFields -Name 'PIAPS' -LegacyItems $legacyPiaps.itens -NewItems $newPiaps.items -Fields @('planta_id', 'reuniao_id', 'problema', 'impacto', 'acao_imediata', 'top3', 'go_and_see', 'suporte_solicitado', 'status')

$legacyEscalations = Invoke-RestMethod -Uri "$LegacyApi/api/escalonamentos"
$newEscalations = Invoke-RestMethod -Uri "$NewApi/api/escalonamentos?pageSize=15"
Assert-SameIds 'escalonamentos' $legacyEscalations.itens $newEscalations.items
Assert-SameFields -Name 'escalonamentos' -LegacyItems $legacyEscalations.itens -NewItems $newEscalations.items -Fields @('piap_id', 'nivel_origem', 'nivel_destino', 'campo_escalonado_id', 'motivo')

$meetingId = $newMeetings.items[0].id
$legacySummary = Invoke-RestMethod -Uri "$LegacyApi/api/reunioes/$meetingId/resumo"
$newSummary = Invoke-RestMethod -Uri "$NewApi/api/reunioes/$meetingId/resumo"
Assert-SameMeetingKpis $legacySummary.indicadores $newSummary.indicadores

Write-Host 'Comparação de conteúdo concluída para as quatro coleções e KPIs do resumo.'