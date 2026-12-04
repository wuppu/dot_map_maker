# Dot Map Maker: which way every window of every building lights, for checking and fixing by hand.
# Writes the pack's window_facing.csv (one row per window; edit its last column, facing, to fix one) and an arrow
# sheet, out/window_facing.png (+ _0, _1 ... parts): every building in its 8 views, each window numbered with an arrow
# (cyan = automatic, red = fixed in the file). Run again after editing to redraw; the file keeps your values.
# Windows on walls a view does not show (behind or edge on): the 8 views are one building turned, so a wall keeps the
# windows it showed in the other views; in a view where that wall is hidden each of them is a gold square on the
# building's edge with a dashed gold arrow: where the generator lets its light out (HiddenWallLights). Wall o (0 front,
# 90, 180 back, 270) of a building at angle a faces a + o on screen; a window facing f is on wall f - a.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\window_facing.ps1
param(
  [string]$Pack = "$PSScriptRoot\..\packs\lakeside_village_8dir",
  [string]$Out = "$PSScriptRoot\..\out",
  [int]$Zoom = 8,
  [int]$RowsPerPart = 5
)
$ErrorActionPreference = 'Stop'
$Pack = [IO.Path]::GetFullPath($Pack); $Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -Path "$PSScriptRoot\..\src\DotMapMaker.cs", "$PSScriptRoot\DotMapImagesDrawing.cs" -ReferencedAssemblies System.Drawing
[DotMapMaker]::Images = New-Object DotMapImagesDrawing
[DotMapMaker]::PackDir = $Pack
Add-Type -AssemblyName System.Drawing

$angs = 0, 45, 90, 135, 180, 225, 270, 315
$names = Get-ChildItem (Join-Path $Pack 'buildings') -Directory | Where-Object { $_.Name -notlike 'castle_*' -and $_.Name -ne 'mine_entrance' -and $_.Name -notlike 'sawmill_*' } | ForEach-Object { $_.Name }

# ---- the table ----
$csv = New-Object System.Text.StringBuilder
[void]$csv.Append("# Window facings of every building view. facing: 0 = down, 45 = down-right, 315 = down-left (any multiple of 45 works).`n")
[void]$csv.Append("# Fix a window by changing its facing; auto is what the generator picks by itself. x,y = the window's first pixel in the sprite (native px).`n")
[void]$csv.Append("# 창문 방향 표: 틀린 창문은 마지막 칸(facing)만 고치세요. 0 = 아래, 45 = 오른쪽 아래, 315 = 왼쪽 아래. 번호는 out\window_facing.png의 번호.`n")
[void]$csv.Append("building,angle,window,x,y,auto,facing`n")
$tables = @{}
foreach ($n in $names) { foreach ($a in $angs) {
  if (-not (Test-Path (Join-Path $Pack ("buildings\$n\{0:000}.png" -f $a)))) { continue }
  $t = [DotMapMaker]::WindowTable($n, $a); $tables["$n|$a"] = $t
  foreach ($w in $t) { [void]$csv.Append(("{0},{1:000},{2},{3},{4},{5},{6}`n" -f $n, $a, $w.Number, $w.X, $w.Y, $w.Auto, $w.Facing)) }
} }
# which walls of each building have windows, and how many (the most seen in one view); square vs turned views compared
$walls = @{}; $wallNote = @()
foreach ($n in $names) {
  $sq = @{0=0;90=0;180=0;270=0}; $tu = @{0=0;90=0;180=0;270=0}
  foreach ($a in $angs) { $t = $tables["$n|$a"]; if ($t -eq $null) { continue }
    $cnt = @{}; foreach ($w in $t) { $o = (($w.Facing - $a) % 360 + 360) % 360; $cnt[$o] = 1 + [int]$cnt[$o] }
    foreach ($o in $cnt.Keys) { if ($a % 90 -eq 0) { $sq[$o] = [Math]::Max($sq[$o], $cnt[$o]) } elseif ($tu.ContainsKey($o)) { $tu[$o] = [Math]::Max($tu[$o], $cnt[$o]) } } }
  $wl = @{}; foreach ($o in 0,90,180,270) { $wl[$o] = [Math]::Max($sq[$o], $tu[$o]); if (($sq[$o] -gt 0) -ne ($tu[$o] -gt 0)) { $wallNote += "$n wall $o : square views $($sq[$o]), turned views $($tu[$o])" } }
  $walls[$n] = $wl
}
$csvPath = Join-Path $Pack ([DotMapMaker]::WindowFacingFile)
[IO.File]::WriteAllText($csvPath, $csv.ToString(), (New-Object System.Text.UTF8Encoding $true))

# ---- the sheet ----
$Z = $Zoom; $CELL = 32 * $Z; $ROWH = $CELL + 16
$bmp = New-Object Drawing.Bitmap (8 * $CELL), (16 + $names.Count * $ROWH)
$g = [Drawing.Graphics]::FromImage($bmp); $g.Clear([Drawing.Color]::FromArgb(255, 52, 60, 52))
$g.TextRenderingHint = 'AntiAliasGridFit'
$hf = New-Object Drawing.Font 'Arial', 11, ([Drawing.FontStyle]::Bold); $lf = New-Object Drawing.Font 'Arial', 10; $nf = New-Object Drawing.Font 'Arial', 8, ([Drawing.FontStyle]::Bold)
for ($i = 0; $i -lt 8; $i++) { $g.DrawString(("angle {0:000}" -f $angs[$i]), $hf, [Drawing.Brushes]::Yellow, ($i * $CELL + 60), 0) }
$dxs = 0, 1, 1, 1, 0, -1, -1, -1; $dys = 1, 1, 0, -1, -1, -1, 0, 1
$fixed = 0; $total = 0
for ($r = 0; $r -lt $names.Count; $r++) {
  $Y0 = 16 + $r * $ROWH
  $g.DrawString($names[$r], $lf, [Drawing.Brushes]::White, 2, $Y0)
  for ($i = 0; $i -lt 8; $i++) {
    $a = $angs[$i]; $f = Join-Path $Pack ("buildings\{0}\{1:000}.png" -f $names[$r], $a); if (-not (Test-Path $f)) { continue }
    $X0 = $i * $CELL; $top = $Y0 + 16
    $src = [Drawing.Bitmap]::FromFile($f); $sw = [int]($src.Width / 2); $sh = [int]($src.Height / 2)
    for ($y = 0; $y -lt $sh; $y++) { for ($x = 0; $x -lt $sw; $x++) {
      $px = $src.GetPixel(2 * $x, 2 * $y); if ($px.A -eq 0) { continue }
      $br = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, [int]($px.R * 0.75), [int]($px.G * 0.75), [int]($px.B * 0.75)))
      $g.FillRectangle($br, $X0 + $x * $Z, $top + $y * $Z, $Z, $Z); $br.Dispose() } }
    $src.Dispose()
    foreach ($w in $tables["$($names[$r])|$a"]) {
      $total++; $isFix = $w.Facing -ne $w.Auto; if ($isFix) { $fixed++ }
      foreach ($pi in $w.Pixels) { $g.FillRectangle([Drawing.Brushes]::Magenta, $X0 + ($pi % $w.SpriteW) * $Z, $top + [int][Math]::Floor($pi / $w.SpriteW) * $Z, $Z, $Z) }
      $cx = 0.0; $cy = 0.0; foreach ($pi in $w.Pixels) { $cx += $pi % $w.SpriteW; $cy += [Math]::Floor($pi / $w.SpriteW) }; $cx /= $w.Pixels.Count; $cy /= $w.Pixels.Count
      $d = [int]($w.Facing / 45) % 8
      $pen = New-Object Drawing.Pen ($(if ($isFix) { [Drawing.Color]::Red } else { [Drawing.Color]::Cyan })), 2
      $pen.EndCap = 'ArrowAnchor'
      $g.DrawLine($pen, [float]($X0 + ($cx + 0.5) * $Z), [float]($top + ($cy + 0.5) * $Z), [float]($X0 + ($cx + 0.5 + $dxs[$d] * 3.5) * $Z), [float]($top + ($cy + 0.5 + $dys[$d] * 3.5) * $Z)); $pen.Dispose()
      # the number, at the arrow's tip (tips of neighbouring windows part)
      $tx = $X0 + ($cx + 0.5 + $dxs[$d] * 4.6) * $Z - 5; $ty = $top + ($cy + 0.5 + $dys[$d] * 4.6) * $Z - 6
      $g.DrawString([string]$w.Number, $nf, [Drawing.Brushes]::Black, [float]($tx + 1), [float]($ty + 1)); $g.DrawString([string]$w.Number, $nf, [Drawing.Brushes]::White, [float]$tx, [float]$ty)
    }
    # windows on the walls this view hides: where the generator lets their light out (HiddenWallLights: the windows
    # seen on that wall in the other views), a gold square with a dashed gold arrow that way
    $bx0 = $sw; $by0 = $sh; $bx1 = -1; $by1 = -1
    $src2 = [Drawing.Bitmap]::FromFile($f); for ($y = 0; $y -lt $sh; $y++) { for ($x = 0; $x -lt $sw; $x++) { if ($src2.GetPixel(2 * $x, 2 * $y).A -gt 0) { $bx0 = [Math]::Min($bx0, $x); $bx1 = [Math]::Max($bx1, $x); $by0 = [Math]::Min($by0, $y); $by1 = [Math]::Max($by1, $y) } } }; $src2.Dispose()
    $hl = [DotMapMaker]::HiddenWallLights($names[$r], $a, $bx0, $by0, $bx1, $by1, $false)
    if ($hl -ne $null) { foreach ($e in $hl) {
      $ex = $X0 + ($e[0] + 0.5) * $Z; $ey = $top + ($e[1] + 0.5) * $Z
      $ypen = New-Object Drawing.Pen ([Drawing.Color]::Gold), 2
      $g.DrawRectangle($ypen, [float]($X0 + $e[0] * $Z + 1), [float]($top + $e[1] * $Z + 1), [float]($Z - 2), [float]($Z - 2))
      $ypen.DashStyle = 'Dash'; $ypen.EndCap = 'ArrowAnchor'
      $g.DrawLine($ypen, [float]$ex, [float]$ey, [float]($ex + $e[2] * 3.5 * $Z), [float]($ey + $e[3] * 3.5 * $Z)); $ypen.Dispose()
    } }
  }
}
$sheet = Join-Path $Out 'window_facing.png'; $bmp.Save($sheet)
# parts small enough to look at
$parts = [int][Math]::Ceiling($names.Count / $RowsPerPart)
for ($k = 0; $k -lt $parts; $k++) {
  $y0 = 16 + $k * $RowsPerPart * $ROWH; $h = [Math]::Min($RowsPerPart * $ROWH, $bmp.Height - $y0)
  $part = New-Object Drawing.Bitmap $bmp.Width, ($h + 16); $pg = [Drawing.Graphics]::FromImage($part)
  $pg.DrawImage($bmp, (New-Object Drawing.Rectangle 0, 0, $bmp.Width, 16), (New-Object Drawing.Rectangle 0, 0, $bmp.Width, 16), 'Pixel')
  $pg.DrawImage($bmp, (New-Object Drawing.Rectangle 0, 16, $bmp.Width, $h), (New-Object Drawing.Rectangle 0, $y0, $bmp.Width, $h), 'Pixel')
  $part.Save((Join-Path $Out "window_facing_$k.png")); $pg.Dispose(); $part.Dispose()
}
"$total windows ($fixed fixed by hand) -> $csvPath ; sheet $sheet ($parts parts)"
if ($wallNote.Count -gt 0) { "walls whose windows square and turned views disagree on (a facing there may be wrong):"; $wallNote }
