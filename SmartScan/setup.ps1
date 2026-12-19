$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$d = "$PSScriptRoot\runtime"
New-Item -ItemType Directory -Force $d | Out-Null
$hashes = @{
    'python.zip' = '4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3'
    'PP-LCNet_x1_0_doc_ori.onnx' = 'AF9A0A4F317FF0709CE752067807F819CB15D883F8ECAD89F28DF1C6EE2D9C92'
    'UVDoc.onnx' = '54CAB30DC2CF347B4F3D6971C833B1C3D84F5EF17280F1F6D15796BFF20E63D6'
    'eng.traineddata' = '7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2'
    'eng.best' = '8280AED0782FE27257A68EA10FE7EF324CA0F8D85BD2FD145D1C2B560BCB66BA'
}
function Get-ScanDependency($url,$file) {
    if (!(Test-Path "$d\$file")) {
        curl.exe --retry 3 -fsSL $url -o "$d\$file.part"
        Move-Item -LiteralPath "$d\$file.part" -Destination "$d\$file"
    }
    if ((Get-FileHash "$d\$file").Hash -ne $hashes[$file]) { throw "Unexpected SHA256 for $file" }
}
Get-ScanDependency 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip' 'python.zip'
Expand-Archive "$d\python.zip" $d -Force
python -m pip install --disable-pip-version-check --only-binary=:all: --no-compile --target $d --python-version 3.12 --upgrade numpy==2.2.6 opencv-python-headless==4.12.0.88 onnxruntime-directml==1.23.0 tesserocr==2.13.0 pillow==13.0.0 pillow-heif==1.9.0
foreach ($m in 'UVDoc','PP-LCNet_x1_0_doc_ori') {
    Get-ScanDependency "https://huggingface.co/PaddlePaddle/${m}_onnx/resolve/main/inference.onnx" "$m.onnx"
}
Get-ScanDependency 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/main/eng.traineddata' 'eng.traineddata'
Get-ScanDependency 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_best/main/eng.traineddata' 'eng.best'
