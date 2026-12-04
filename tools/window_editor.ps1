# Dot Map Maker: window light editor (user choice: fixed on the pictures, not in a table).
# Shows every building in its 8 views with the way each window lights and where each hidden wall (a wall the view does
# not show) lets its light out. Click a window to set its direction; click, drag or add a hidden light; Save writes the
# pack's window_facing.csv and hidden_lights.csv (both read by every Build).
# 창문 불빛 편집기: 그림에서 창문을 눌러 방향을 정하고, 숨은 벽 불빛을 옮기거나 더하고 지운 뒤 저장합니다.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\window_editor.ps1   then open http://localhost:8766/
param(
  [string]$Pack = "$PSScriptRoot\..\packs\lakeside_village_8dir",
  [int]$Port = 8766
)
$ErrorActionPreference = 'Stop'
$Pack = [IO.Path]::GetFullPath($Pack)
Add-Type -Path "$PSScriptRoot\..\src\DotMapMaker.cs", "$PSScriptRoot\DotMapImagesDrawing.cs" -ReferencedAssemblies System.Drawing
[DotMapMaker]::Images = New-Object DotMapImagesDrawing
[DotMapMaker]::PackDir = $Pack
$angs = 0, 45, 90, 135, 180, 225, 270, 315
$names = Get-ChildItem (Join-Path $Pack 'buildings') -Directory | Where-Object { $_.Name -notlike 'castle_*' -and $_.Name -ne 'mine_entrance' -and $_.Name -notlike 'sawmill_*' } | ForEach-Object { $_.Name }
$page = Join-Path $PSScriptRoot 'window_editor.html'

function Get-ViewList([string]$n) { $angs | Where-Object { Test-Path (Join-Path $Pack ("buildings\$n\{0:000}.png" -f $_)) } }
function Join-Lights($list) { if ($null -eq $list) { return '[]' }; '[' + (($list | ForEach-Object { '[' + $_[0] + ',' + $_[1] + ',' + $_[2] + ']' }) -join ',') + ']' }

function Get-Data {
  $sb = New-Object System.Text.StringBuilder
  [void]$sb.Append('{"buildings":[')
  $firstB = $true
  foreach ($n in $names) {
    if (-not $firstB) { [void]$sb.Append(',') }; $firstB = $false
    [void]$sb.Append('{"name":"' + $n + '","views":[')
    $firstV = $true
    foreach ($a in (Get-ViewList $n)) {
      if (-not $firstV) { [void]$sb.Append(',') }; $firstV = $false
      $t = [DotMapMaker]::WindowTable($n, $a)
      $byHand = $false; $hl = [DotMapMaker]::HiddenLights($n, $a, [ref]$byHand); $auto = [DotMapMaker]::HiddenLightsAuto($n, $a)
      $w = 32; $h = 32; if ($t.Count -gt 0) { $w = $t[0].SpriteW; $h = $t[0].SpriteH }
      [void]$sb.Append('{"a":' + $a + ',"w":' + $w + ',"h":' + $h + ',"windows":[')
      $firstW = $true
      foreach ($wi in $t) {
        if (-not $firstW) { [void]$sb.Append(',') }; $firstW = $false
        [void]$sb.Append('{"n":' + $wi.Number + ',"x":' + $wi.X + ',"y":' + $wi.Y + ',"auto":' + $wi.Auto + ',"facing":' + $wi.Facing + ',"px":[' + ($wi.Pixels -join ',') + ']}')
      }
      [void]$sb.Append('],"hidden":' + (Join-Lights $hl) + ',"hiddenAuto":' + (Join-Lights $auto) + ',"hiddenByHand":' + $byHand.ToString().ToLower() + ',"known":' + ($null -ne $auto).ToString().ToLower() + '}')
    }
    [void]$sb.Append(']}')
  }
  [void]$sb.Append(']}')
  $sb.ToString()
}

# body: {"windows":[{"b","a","x","y","facing"}...], "hidden":[{"b","a","lights":[[x,y,f]...]}...]} (hidden: the hand-set views only)
function Save-Data([string]$body) {
  $d = $body | ConvertFrom-Json
  $face = @{}; foreach ($w in $d.windows) { $face["$($w.b)|$($w.a)|$($w.x)|$($w.y)"] = [int]$w.facing }
  $csv = New-Object System.Text.StringBuilder
  [void]$csv.Append("# Window facings of every building view. facing: 0 = down, 45 = down-right, 315 = down-left (any multiple of 45 works).`n")
  [void]$csv.Append("# Edit on the pictures: tools\window_editor.ps1. x,y = the window's first pixel in the sprite (native px); auto = the generator's own pick.`n")
  [void]$csv.Append("# 창문 방향 표: tools\window_editor.ps1 편집기에서 그림을 보고 고치세요. 0 = 아래, 45 = 오른쪽 아래, 315 = 왼쪽 아래.`n")
  [void]$csv.Append("building,angle,window,x,y,auto,facing`n")
  [DotMapMaker]::ReloadWindowData()
  foreach ($n in $names) { foreach ($a in (Get-ViewList $n)) { foreach ($wi in [DotMapMaker]::WindowTable($n, $a)) {
    $k = "$n|$a|$($wi.X)|$($wi.Y)"; $f = $wi.Facing; if ($face.ContainsKey($k)) { $f = $face[$k] }
    [void]$csv.Append(("{0},{1:000},{2},{3},{4},{5},{6}`n" -f $n, $a, $wi.Number, $wi.X, $wi.Y, $wi.Auto, $f))
  } } }
  $hid = New-Object System.Text.StringBuilder
  [void]$hid.Append("# Hidden-wall lights set by hand (tools\window_editor.ps1): a view listed here uses these instead of the automatic ones.`n")
  [void]$hid.Append("# x,y = sprite px where the light leaves; facing = its direction on screen (90 right, 270 left, 180 up, 135 up-right, 225 up-left; -1: this view has none).`n")
  [void]$hid.Append("# 숨은 벽 불빛 (편집기에서 정한 것): 여기 있는 방향 그림은 자동 대신 이 불빛을 씁니다.`n")
  [void]$hid.Append("building,angle,x,y,facing`n")
  foreach ($v in $d.hidden) {
    if ($v.lights.Count -eq 0) { [void]$hid.Append(("{0},{1:000},0,0,-1`n" -f $v.b, [int]$v.a)); continue }
    foreach ($l in $v.lights) { [void]$hid.Append(("{0},{1:000},{2},{3},{4}`n" -f $v.b, [int]$v.a, [int]$l[0], [int]$l[1], [int]$l[2])) }
  }
  $enc = New-Object System.Text.UTF8Encoding $true
  [IO.File]::WriteAllText((Join-Path $Pack ([DotMapMaker]::WindowFacingFile)), $csv.ToString(), $enc)
  [IO.File]::WriteAllText((Join-Path $Pack ([DotMapMaker]::HiddenLightsFile)), $hid.ToString(), $enc)
  [DotMapMaker]::ReloadWindowData()
}

function Send-Reply($ctx, [int]$code, [string]$type, [byte[]]$bytes) {
  $ctx.Response.StatusCode = $code; $ctx.Response.ContentType = $type
  $ctx.Response.Headers.Add('Cache-Control', 'no-store')
  $ctx.Response.ContentLength64 = $bytes.Length; $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length); $ctx.Response.Close()
}
function Send-Text($ctx, [int]$code, [string]$type, [string]$text) { Send-Reply $ctx $code $type ([Text.Encoding]::UTF8.GetBytes($text)) }

$listener = New-Object Net.HttpListener
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
"window editor: http://localhost:$Port/  (Ctrl+C to stop)"
try {
  while ($listener.IsListening) {
    $ctx = $listener.GetContext()
    try {
      $path = $ctx.Request.Url.AbsolutePath
      if ($path -eq '/') { Send-Text $ctx 200 'text/html; charset=utf-8' ([IO.File]::ReadAllText($page)) }
      elseif ($path -eq '/data') { Send-Text $ctx 200 'application/json; charset=utf-8' (Get-Data) }
      elseif ($path -eq '/sprite') {
        $b = $ctx.Request.QueryString['b']; $a = [int]$ctx.Request.QueryString['a']
        if ($names -notcontains $b) { Send-Text $ctx 404 'text/plain' 'no such building'; continue }
        Send-Reply $ctx 200 'image/png' ([IO.File]::ReadAllBytes((Join-Path $Pack ("buildings\$b\{0:000}.png" -f $a))))
      }
      elseif ($path -eq '/save' -and $ctx.Request.HttpMethod -eq 'POST') {
        $r = New-Object IO.StreamReader($ctx.Request.InputStream, [Text.Encoding]::UTF8); $body = $r.ReadToEnd(); $r.Close()
        Save-Data $body
        Send-Text $ctx 200 'application/json; charset=utf-8' (Get-Data)
        "saved $(Get-Date -Format HH:mm:ss)"
      }
      else { Send-Text $ctx 404 'text/plain' 'not found' }
    } catch {
      "error: $_"
      try { Send-Text $ctx 500 'text/plain; charset=utf-8' ("$_") } catch {}
    }
  }
} finally { $listener.Stop() }
