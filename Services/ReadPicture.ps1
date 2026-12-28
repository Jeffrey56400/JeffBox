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
$null=[Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
$null=[Windows.Graphics.Imaging.BitmapDecoder,Windows.Foundation,ContentType=WindowsRuntime]
$null=[Windows.Graphics.Imaging.SoftwareBitmap,Windows.Foundation,ContentType=WindowsRuntime]
$null=[Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime]
$null=[Windows.Storage.Streams.IRandomAccessStream,Windows.Foundation,ContentType=WindowsRuntime]
$engine=[Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if(!$engine) {
  $language=[Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages | Select-Object -First 1
  if(!$language){throw 'No OCR language installed.'}
  $engine=[Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($language)
}
$mem=[IO.File]::OpenRead($path)
$stream=[System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($mem)
try{
  $decoder=Resolve-LocalOperation ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
  $image=Resolve-LocalOperation ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
  try{
    $result=Resolve-LocalOperation ($engine.RecognizeAsync($image)) ([Windows.Media.Ocr.OcrResult])
    foreach($line in $result.Lines){[Console]::WriteLine($line.Text)}
  }finally{$image.Dispose()}
}finally{$stream.Dispose();$mem.Dispose()}
