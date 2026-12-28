# Builds "TV Gaming.exe" in the folder of this script, with the compiler that ships with Windows.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
Add-Type -AssemblyName System.Drawing

# Icon: a TV with a play triangle (256 px PNG inside an .ico)
$bmp = [Drawing.Bitmap]::new(256, 256)
$g = [Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$blue = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(26, 115, 200))
$dark = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(23, 29, 37))
$g.FillRectangle($blue, 8, 36, 240, 160)
$g.FillRectangle($dark, 24, 52, 208, 128)
$g.FillRectangle($blue, 72, 208, 112, 16)
$g.FillPolygon([Drawing.Brushes]::White, [Drawing.Point[]]@([Drawing.Point]::new(102, 74), [Drawing.Point]::new(102, 158), [Drawing.Point]::new(170, 116)))
$g.Dispose()
$ms = [IO.MemoryStream]::new(); $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $png = $ms.ToArray()
$w = [IO.BinaryWriter]::new([IO.File]::Create("$here\icon.ico"))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)
$w.Write([byte[]](0, 0, 0, 0)); $w.Write([uint16]1); $w.Write([uint16]32)
$w.Write([uint32]$png.Length); $w.Write([uint32]22); $w.Write($png); $w.Close()

@'
<?xml version="1.0" encoding="utf-8"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <assemblyIdentity name="TVGaming" version="1.0.0.0"/>
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3"><security><requestedPrivileges><requestedExecutionLevel level="asInvoker" uiAccess="false"/></requestedPrivileges></security></trustInfo>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1"><application><supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}"/></application></compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3"><windowsSettings><dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true</dpiAware></windowsSettings></application>
</assembly>
'@ | Set-Content "$here\app.manifest" -Encoding utf8

& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ `
    "/out:$here\TV Gaming.exe" "/win32icon:$here\icon.ico" "/win32manifest:$here\app.manifest" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "$here\TVGaming.cs"
if ($LASTEXITCODE) { throw "Build failed" }
