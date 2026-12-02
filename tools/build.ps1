# Dot Map Maker: build a map.
# Usage (from any folder):
#   powershell -NoProfile -ExecutionPolicy Bypass -File D:\tranc\DotMapMaker\tools\build.ps1
#   ... -Seed 11 -Out D:\tranc\DotMapMaker\out\test -PaletteRule:$false -Tone
param(
  [int]$Seed = 7,
  [string]$Out = "$PSScriptRoot\..\out",
  [string]$Pack = "$PSScriptRoot\..\packs\lakeside_village_8dir",
  [switch]$Tone,                       # shift colours toward reference\game_background.png
  [bool]$PaletteRule = $true,          # fixed palette (terrain 14 / trees 28 / buildings 8)
  [switch]$Focus,                      # tilt-shift blur (off by default)
  [switch]$StaticClouds,               # paint cloud reflections into the water (off: the game moves them)
  [int]$MaxClump = 10,
  [switch]$NoPlaza,                   # no stone court for a game board in the middle
  [switch]$RandomLayout,               # lakes, river, villages, manor, paths and bridges from the seed (default: the hand-made layout)
  # size of each village (building clump) in -RandomLayout: one value for all (small/medium/large/xlarge/xxlarge/huge),
  # mixed (random per village: small..xlarge 22% each, xxlarge 8%, huge 4%), or a list naming each village in turn, e.g. xxlarge,small,small
  [ValidatePattern('^(small|medium|large|xlarge|xxlarge|huge|mixed)(,(small|medium|large|xlarge|xxlarge|huge|mixed))*$')][string[]]$VillageSize = 'medium',
  # how many villages in -RandomLayout, as a share of the usual number (0.25 .. 1)
  [ValidateRange(0.25, 1.0)][double]$VillageAmount = 1.0,
  [int]$VillageSeed = 0,                # the villages' own random stream (0: from -Seed, as before)
  # canvas size: a scale of the default 880x900 (1, 1.5, 2 ...) or an exact WIDTHxHEIGHT in world px (even, at least 640x360)
  [ValidatePattern('^(\d+(\.\d+)?|\d+x\d+)$')][string]$MapSize = '1'
)
$ErrorActionPreference = 'Stop'
$Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -Path "$PSScriptRoot\..\src\DotMapMaker.cs", "$PSScriptRoot\DotMapImagesDrawing.cs" -ReferencedAssemblies System.Drawing
[DotMapMaker]::Images = New-Object DotMapImagesDrawing
[DotMapMaker]::PackDir = [IO.Path]::GetFullPath($Pack)
if ($Tone) { [DotMapMaker]::ToneRef = [IO.Path]::GetFullPath("$PSScriptRoot\..\reference\game_background.png") }
[DotMapMaker]::PaletteRule = $PaletteRule
[DotMapMaker]::Focus = [bool]$Focus
[DotMapMaker]::StaticClouds = [bool]$StaticClouds
[DotMapMaker]::MaxClump = $MaxClump
[DotMapMaker]::RandomLayout = [bool]$RandomLayout
[DotMapMaker]::Plaza = -not $NoPlaza
[DotMapMaker]::VillageSize = ($VillageSize -join ',').ToLower()
[DotMapMaker]::VillageAmount = $VillageAmount
[DotMapMaker]::VillageSeed = $VillageSeed
if ($MapSize -match '^(\d+)x(\d+)$') { [DotMapMaker]::MapW = [int]$Matches[1]; [DotMapMaker]::MapH = [int]$Matches[2] }
else { $s = [double]::Parse($MapSize, [Globalization.CultureInfo]::InvariantCulture); [DotMapMaker]::MapW = [int]([Math]::Round(880 * $s / 2) * 2); [DotMapMaker]::MapH = [int]([Math]::Round(900 * $s / 2) * 2) }
if ($RandomLayout) { [DotMapMaker]::NoiseSalt = $Seed * 1013 }
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = [DotMapMaker]::Build($Out, $Seed)
Copy-Item "$PSScriptRoot\..\preview\preview.html" "$Out\preview.html" -Force
"$r  ($([int]$sw.Elapsed.TotalSeconds)s) -> $Out"


