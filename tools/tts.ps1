# Renders one SSML string with a Windows OneCore voice (WinRT) to a WAV file. Used by tools/make-audio.py.
# -Desktop: use a SAPI desktop voice (System.Speech) at 22.05 kHz instead.
param([Parameter(Mandatory)][string]$SsmlFile, [Parameter(Mandatory)][string]$Out, [switch]$Desktop)
$ErrorActionPreference = 'Stop'
if ($Desktop) {
    Add-Type -AssemblyName System.Speech
    $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(22050, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
    $s.SetOutputToWaveFile($Out, $format)
    $s.SpeakSsml((Get-Content $SsmlFile -Raw))
    $s.Dispose()
    return
}
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType = WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
function Await($op, [Type]$type) { $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op)); $t.Wait(); $t.Result }

$synth = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer
$stream = Await ($synth.SynthesizeSsmlToStreamAsync((Get-Content $SsmlFile -Raw))) ([Windows.Media.SpeechSynthesis.SpeechSynthesisStream])
$reader = New-Object Windows.Storage.Streams.DataReader($stream.GetInputStreamAt(0))
$size = [uint32]$stream.Size
$null = Await ($reader.LoadAsync($size)) ([uint32])
$bytes = New-Object byte[] $size
$reader.ReadBytes($bytes)
[IO.File]::WriteAllBytes($Out, $bytes)
