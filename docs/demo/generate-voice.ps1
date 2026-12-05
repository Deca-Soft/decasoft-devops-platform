<#
.SYNOPSIS
  Generates the voice-over for the demo video with Azure AI Speech (text to speech).

.DESCRIPTION
  Reads narration.json (one entry per scene) and writes one MP3 per scene to .\audio\.
  The key is read from an environment variable and is never written to disk.

.EXAMPLE
  $env:AZURE_SPEECH_KEY = "<your key>"
  $env:AZURE_SPEECH_REGION = "eastus"
  .\generate-voice.ps1
#>
param(
  [string]$Voice = "en-US-AndrewMultilingualNeural",
  [string]$Rate = "-5%"
)

$ErrorActionPreference = "Stop"
$key = $env:AZURE_SPEECH_KEY
$region = $env:AZURE_SPEECH_REGION
if (-not $key -or -not $region) { throw "Set AZURE_SPEECH_KEY and AZURE_SPEECH_REGION first." }

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$items = Get-Content -Raw -Encoding UTF8 (Join-Path $here "narration.json") | ConvertFrom-Json
$outDir = Join-Path $here "audio"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$uri = "https://$region.tts.speech.microsoft.com/cognitiveservices/v1"
$headers = @{
  "Ocp-Apim-Subscription-Key" = $key
  "X-Microsoft-OutputFormat"  = "audio-24khz-96kbitrate-mono-mp3"
  "User-Agent"                = "devops-platform-demo"
}

foreach ($it in $items) {
  $text = [System.Security.SecurityElement]::Escape($it.text)
  $ssml = "<speak version='1.0' xml:lang='en-US'><voice name='$Voice'><prosody rate='$Rate'>$text</prosody></voice></speak>"
  $out = Join-Path $outDir ("{0}.mp3" -f $it.id)
  Invoke-RestMethod -Method Post -Uri $uri -Headers $headers -ContentType "application/ssml+xml; charset=utf-8" `
    -Body ([System.Text.Encoding]::UTF8.GetBytes($ssml)) -OutFile $out
  Write-Host "OK  $($it.id)"
}
Write-Host "Done: $($items.Count) files in $outDir"
