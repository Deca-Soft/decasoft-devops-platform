<#
.SYNOPSIS
  Generates the voice-over for the demo video with ElevenLabs (text to speech).

.DESCRIPTION
  Reads narration.json (one entry per scene) and writes one MP3 per scene to .\audio\.
  The API key is read from an environment variable and is never written to disk.
  About 3,000 characters in total, so it fits the free plan.

.EXAMPLE
  $env:ELEVENLABS_API_KEY = "<your key>"
  .\generate-voice-elevenlabs.ps1
#>
param(
  # Leave empty to pick automatically a voice your plan can use through the API.
  [string]$VoiceId = "",
  # Flash v2.5 uses fewer credits per character than Multilingual v2.
  [string]$Model = "eleven_flash_v2_5",
  # Narration file: narration.json (happy path) or narration-edit.json (DevOps fixes and approves).
  [string]$Narration = "narration.json"
)

$ErrorActionPreference = "Stop"
$key = $env:ELEVENLABS_API_KEY
# Otherwise use the copy saved encrypted for this Windows user (outside the repository).
$secretFile = Join-Path $env:USERPROFILE ".secrets\elevenlabs.clixml"
if (-not $key -and (Test-Path $secretFile)) { $key = [System.Net.NetworkCredential]::new("", (Import-Clixml $secretFile)).Password }
if (-not $key) { throw "Set ELEVENLABS_API_KEY first, or save the key in $secretFile." }

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$items = Get-Content -Raw -Encoding UTF8 (Join-Path $here $Narration) | ConvertFrom-Json
$outDir = Join-Path $here "audio"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$headers = @{ "xi-api-key" = $key; "Accept" = "audio/mpeg" }

function Test-Voice($id) {
  try {
    $b = @{ text = "Test."; model_id = $Model } | ConvertTo-Json -Compress
    Invoke-RestMethod -Method Post -Uri "https://api.elevenlabs.io/v1/text-to-speech/$id`?output_format=mp3_22050_32" -Headers $headers `
      -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($b)) -OutFile (Join-Path $env:TEMP "el-test.mp3")
    return $true
  } catch { return $false }
}

if (-not $VoiceId) {
  # Free plans can only use some voices through the API. Try each voice in the account until one works.
  $voices = (Invoke-RestMethod -Method Get -Uri "https://api.elevenlabs.io/v1/voices" -Headers @{ "xi-api-key" = $key }).voices
  Write-Host "Voices in your account: $($voices.Count). Looking for one the free plan can use..."
  foreach ($v in $voices) {
    Write-Host ("  trying {0} ({1}) ... " -f $v.name, $v.category) -NoNewline
    if (Test-Voice $v.voice_id) { Write-Host "OK"; $VoiceId = $v.voice_id; break } else { Write-Host "not allowed" }
  }
  if (-not $VoiceId) { throw "None of the voices in your account can be used through the API on the free plan." }
}

$uri = "https://api.elevenlabs.io/v1/text-to-speech/$VoiceId`?output_format=mp3_44100_128"

foreach ($it in $items) {
  $body = @{ text = $it.text; model_id = $Model } | ConvertTo-Json -Compress
  $out = Join-Path $outDir ("{0}.mp3" -f $it.id)
  Invoke-RestMethod -Method Post -Uri $uri -Headers $headers -ContentType "application/json; charset=utf-8" `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($body)) -OutFile $out
  Write-Host "OK  $($it.id)"
  Start-Sleep -Milliseconds 400
}
Write-Host "Done: $($items.Count) files in $outDir"
