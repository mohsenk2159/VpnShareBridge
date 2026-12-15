$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$appDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$sdk = "$env:LOCALAPPDATA\Android\Sdk"
$bt = "$sdk\build-tools\36.0.0"
$androidJar = "$sdk\platforms\android-35\android.jar"
$javac = "C:\Program Files\Microsoft\jdk-17.0.21.21-hotspot\bin\javac.exe"
$keytool = "C:\Program Files\Microsoft\jdk-17.0.21.21-hotspot\bin\keytool.exe"

$buildDir = Join-Path $appDir "build"
Remove-Item $buildDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $buildDir, "$buildDir\res_zip", "$buildDir\gen", "$buildDir\classes", "$buildDir\dex" | Out-Null

# 1. Generate launcher PNG icons
$densities = @{ "mdpi" = 48; "hdpi" = 72; "xhdpi" = 96; "xxhdpi" = 144 }
foreach ($kv in $densities.GetEnumerator()) {
    $resFolder = Join-Path $appDir "res\mipmap-$($kv.Key)"
    New-Item -ItemType Directory -Force -Path $resFolder | Out-Null
    $s = $kv.Value
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($s * 0.06)
    $w = [float]($s - 2 * $pad)
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, $w, $w)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = [float]($w * 0.24); $d = $r * 2
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $brushBg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(255, 16, 185, 129), [System.Drawing.Color]::FromArgb(255, 15, 23, 42), 45)
    $g.FillPath($brushBg, $path)

    $shield = New-Object System.Drawing.Drawing2D.GraphicsPath
    $cx = [float]($s * 0.5)
    $pts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($cx, [float]($s * 0.22)),
        [System.Drawing.PointF]::new($cx + [float]($s * 0.26), [float]($s * 0.33)),
        [System.Drawing.PointF]::new($cx + [float]($s * 0.22), [float]($s * 0.58)),
        [System.Drawing.PointF]::new($cx, [float]($s * 0.78)),
        [System.Drawing.PointF]::new($cx - [float]($s * 0.22), [float]($s * 0.58)),
        [System.Drawing.PointF]::new($cx - [float]($s * 0.26), [float]($s * 0.33))
    )
    $shield.AddPolygon($pts)
    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 248, 250, 252))
    $g.FillPath($whiteBrush, $shield)

    $dotR = [float]($s * 0.10)
    $accentBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 16, 185, 129))
    $g.FillEllipse($accentBrush, $cx - $dotR, [float]($s * 0.49 - $dotR), $dotR * 2, $dotR * 2)

    $bmp.Save((Join-Path $resFolder "ic_launcher.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

# 2. Compile resources & link base APK via aapt2
& "$bt\aapt2.exe" compile --dir (Join-Path $appDir "res") -o "$buildDir\res.zip"
if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed" }

& "$bt\aapt2.exe" link `
    -o "$buildDir\base.apk" `
    -I $androidJar `
    --manifest (Join-Path $appDir "AndroidManifest.xml") `
    --java "$buildDir\gen" `
    "$buildDir\res.zip"
if ($LASTEXITCODE -ne 0) { throw "aapt2 link failed" }

# 3. Compile Java sources
$javaFiles = @(Get-ChildItem -Path (Join-Path $appDir "src"), "$buildDir\gen" -Filter "*.java" -Recurse | Select-Object -ExpandProperty FullName)
& $javac -encoding UTF-8 --release 11 -classpath $androidJar -d "$buildDir\classes" @javaFiles
if ($LASTEXITCODE -ne 0) { throw "javac failed" }

# 4. Dex via d8
$classFiles = @(Get-ChildItem -Path "$buildDir\classes" -Filter "*.class" -Recurse | Select-Object -ExpandProperty FullName)
& "$bt\d8.bat" --min-api 24 --lib $androidJar --output "$buildDir\dex" @classFiles
if ($LASTEXITCODE -ne 0) { throw "d8 failed" }

# 5. Add classes.dex into base.apk
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open("$buildDir\base.apk", [System.IO.Compression.ZipArchiveMode]::Update)
[System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$buildDir\dex\classes.dex", "classes.dex") | Out-Null
$zip.Dispose()

# 6. Zipalign
& "$bt\zipalign.exe" -f -p 4 "$buildDir\base.apk" "$buildDir\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "zipalign failed" }

# 7. Sign with persistent keystore
$keystore = Join-Path $appDir "vpnshare_bridge.jks"
if (-not (Test-Path $keystore)) {
    & $keytool -genkeypair -v -keystore $keystore -storepass vpnshare123 -alias vpnshare -keypass vpnshare123 -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=VpnShareBridge, O=VpnShareBridge"
    if ($LASTEXITCODE -ne 0) { throw "keytool failed" }
}

$outApk = Join-Path (Split-Path -Parent $appDir) "App\VpnShareBridgeMobile.apk"
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outApk) | Out-Null
& "$bt\apksigner.bat" sign --ks $keystore --ks-pass pass:vpnshare123 --key-pass pass:vpnshare123 --out $outApk "$buildDir\aligned.apk"
if ($LASTEXITCODE -ne 0) { throw "apksigner failed" }

& "$bt\apksigner.bat" verify --verbose $outApk
Get-Item $outApk | Select-Object Name, Length
