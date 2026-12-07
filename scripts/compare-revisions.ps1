param([Parameter(Mandatory)][string]$ReferenceImage)
$ErrorActionPreference = 'Stop'
$apiId = docker compose ps -q api
if (!$apiId) { throw 'Current API must be running' }
$api = (docker inspect $apiId | ConvertFrom-Json)[0]
$network = @($api.NetworkSettings.Networks.PSObject.Properties.Name)[0]
$name = 'pgr-ab-' + [Guid]::NewGuid().ToString('N')
$current = 'http://' + (docker compose port api 8080)
$envArgs = @($api.Config.Env | Where-Object { $_ -match '^(ConnectionStrings__Pgr|ASPNETCORE_ENVIRONMENT|ASPNETCORE_HTTP_PORTS)=' } | ForEach-Object { '--env'; $_ })

function Measure-Route($url) {
  $status, $seconds = (& curl.exe -sS --max-time 60 -o NUL -w '%{http_code} %{time_total}' $url) -split ' '
  if ($LASTEXITCODE -ne 0 -or $status -ne '200') { throw "Invalid response from $url" }
  [double]::Parse($seconds, [Globalization.CultureInfo]::InvariantCulture) * 1000
}

docker run --pull never --detach --name $name --network $network -p '127.0.0.1::8080' @envArgs $ReferenceImage | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not start the local reference image' }
try {
  $old = 'http://' + (docker port $name 8080/tcp)
  & curl.exe --retry 10 --retry-all-errors --retry-delay 1 --max-time 10 -fsS -o NUL "$old/api/piaps?pageSize=1"
  if ($LASTEXITCODE -ne 0) { throw 'Reference API did not start' }
  $cursor = (Invoke-RestMethod "$old/api/piaps?pageSize=1").nextCursor
  if (!$cursor) { throw 'Missing reference cursor' }
  Measure-Route "$old/api/escalonamentos?pageSize=1&cursor=$cursor" | Out-Null
  foreach ($route in 'reunioes?pageSize=12','dashboard/1?pageSize=10&dias=10','piaps?pageSize=12','escalonamentos?pageSize=15','reunioes/{0}/resumo') {
    $before = @(); $after = @()
    foreach ($iteration in 0..43) {
      $path = '/api/' + ($route -f (1 + $iteration % 2))
      if (($iteration -shr 1) % 2) {
        $latest = Measure-Route ($current + $path); $previous = Measure-Route ($old + $path)
      } else {
        $previous = Measure-Route ($old + $path); $latest = Measure-Route ($current + $path)
      }
      if ($iteration -ge 4) { $before += $previous; $after += $latest }
    }
    $before = @($before | Sort-Object); $after = @($after | Sort-Object)
    '{0}: before median/p95 {1:N2}/{2:N2} ms; after {3:N2}/{4:N2} ms' -f $route,(($before[19]+$before[20])/2),$before[37],(($after[19]+$after[20])/2),$after[37]
  }
} finally {
  docker rm -f $name | Out-Null
}