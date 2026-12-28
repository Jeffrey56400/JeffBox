$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::InputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$path=[Console]::ReadLine()
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$await = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
  $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -like 'IAsyncOperation?1'
} | Select-Object -First 1
function Resolve-LocalOperation($promise,[Type]$kind) {
    $task=$await.MakeGenericMethod($kind).Invoke($null,@($promise))
    $task.GetAwaiter().GetResult()
}
$wav=[Console]::ReadLine()
$null=[Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
$null=[Windows.Media.Transcoding.MediaTranscoder,Windows.Media,ContentType=WindowsRuntime]
$null=[Windows.Media.Transcoding.PrepareTranscodeResult,Windows.Media,ContentType=WindowsRuntime]
$null=[Windows.Media.MediaProperties.MediaEncodingProfile,Windows.Media,ContentType=WindowsRuntime]
$null=[Windows.Media.MediaProperties.AudioEncodingQuality,Windows.Media,ContentType=WindowsRuntime]
$null=[Windows.Media.MediaProperties.AudioEncodingProperties,Windows.Media,ContentType=WindowsRuntime]
$from=Resolve-LocalOperation ([Windows.Storage.StorageFile]::GetFileFromPathAsync($path)) ([Windows.Storage.StorageFile])
$to=Resolve-LocalOperation ([Windows.Storage.StorageFile]::GetFileFromPathAsync($wav)) ([Windows.Storage.StorageFile])
$profile=[Windows.Media.MediaProperties.MediaEncodingProfile]::CreateWav([Windows.Media.MediaProperties.AudioEncodingQuality]::Medium)
$profile.Audio=[Windows.Media.MediaProperties.AudioEncodingProperties]::CreatePcm(16000,1,16)
$transcoder=[Windows.Media.Transcoding.MediaTranscoder]::new()
$prep=Resolve-LocalOperation ($transcoder.PrepareFileTranscodeAsync($from,$to,$profile)) ([Windows.Media.Transcoding.PrepareTranscodeResult])
if(!$prep.CanTranscode){throw $prep.FailureReason}
$async=$prep.TranscodeAsync()
$asTask=[System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -like 'IAsyncActionWithProgress?1'} | Select-Object -First 1
$pending=$asTask.MakeGenericMethod([double]).Invoke($null,@($async))
$pending.Wait()
$path=$wav
Add-Type -AssemblyName System.Speech
$all = @([System.Speech.Recognition.SpeechRecognitionEngine]::InstalledRecognizers())
if($all.Count -eq 0){throw 'Speech language not installed.'}
$choice = @($all | Where-Object { $_.Culture.Name -eq [System.Globalization.CultureInfo]::CurrentUICulture.Name })[0]
if(!$choice){$choice=$all[0]}
$engine=[System.Speech.Recognition.SpeechRecognitionEngine]::new($choice)
try { $engine.MaxAlternates=12 } catch [System.NotSupportedException] { }
$engine.LoadGrammar([System.Speech.Recognition.DictationGrammar]::new())
$audio=[IO.File]::OpenRead($path)
$reader=[IO.BinaryReader]::new($audio)
$audio.Position=12
while($audio.Position+8 -le $audio.Length){
    $chunk=[Text.Encoding]::ASCII.GetString($reader.ReadBytes(4))
    $len=$reader.ReadUInt32()
    if($chunk -eq 'data'){break}
    $audio.Position+=$len+($len%2)
}
if($chunk -ne 'data' -or $len -eq 0){throw 'Empty PCM stream.'}
$format=[System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000,[System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,[System.Speech.AudioFormat.AudioChannel]::Mono)
$engine.SetInputToAudioStream($audio,$format)
$null = Register-ObjectEvent -InputObject $engine -EventName SpeechRecognized -SourceIdentifier 'speech'
$null = Register-ObjectEvent -InputObject $engine -EventName SpeechRecognitionRejected -SourceIdentifier 'rejected'
$null = Register-ObjectEvent -InputObject $engine -EventName RecognizeCompleted -SourceIdentifier 'complete'
try {
 $engine.RecognizeAsync([System.Speech.Recognition.RecognizeMode]::Multiple)
 while($true) {
    $message=Wait-Event
    $id=$message.SourceIdentifier
    $response=$message.SourceEventArgs
    Remove-Event -EventIdentifier $message.EventIdentifier
    if($id -eq 'complete'){
       if($response.Error){throw $response.Error}
       break
    }
    $match=$response.Result
    if(!$match -or !$match.Audio){continue}
    $line=[ordered]@{Start=[int64]$match.Audio.AudioPosition.TotalMilliseconds;Duration=[int64]$match.Audio.Duration.TotalMilliseconds;Text=$match.Text;Score=$match.Confidence;Rejected=($id -eq 'rejected');Language=$choice.Culture.Name}
    # Keep alternatives local. Some recognizers only provide a single transcription.
    if($match.Text.Length -le 1024){
       $line.Words=@($match.Words | Where-Object {$_.Text -and $_.Text.Length -le 128} |
          Select-Object -First 96 | ForEach-Object { [ordered]@{Text=$_.Text;Score=$_.Confidence} })
       $line.Alternatives=@($match.Alternates | Where-Object {$_.Text -and $_.Text -cne $match.Text -and $_.Text.Length -le 1024} |
          Select-Object -First 11 | ForEach-Object { $_.Text })
    }
    [Console]::WriteLine(($line | ConvertTo-Json -Depth 4 -Compress))
 }
} finally { $engine.Dispose();$reader.Dispose() }
