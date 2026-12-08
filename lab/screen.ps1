# Снимок экрана машины Hyper-V в PNG (для отладки): screen.ps1 <имя машины> <файл.png>
param([string]$Name, [string]$Png)
$vm = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$Name'"
$vsms = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_VirtualSystemManagementService
$sd = Get-CimAssociatedInstance -InputObject $vm -ResultClassName Msvm_VirtualSystemSettingData | Where-Object VirtualSystemType -eq "Microsoft:Hyper-V:System:Realized" | Select-Object -First 1
$w = 640; $h = 480
$r = Invoke-CimMethod -InputObject $vsms -MethodName GetVirtualSystemThumbnailImage -Arguments @{ TargetSystem = $sd; WidthPixels = [uint16]$w; HeightPixels = [uint16]$h }
if ($r.ReturnValue -ne 0 -or -not $r.ImageData) { throw "Снимок не получен, код $($r.ReturnValue)" }
Add-Type -AssemblyName System.Drawing
$bmp = New-Object Drawing.Bitmap($w, $h, [Drawing.Imaging.PixelFormat]::Format16bppRgb565)
$bd = $bmp.LockBits((New-Object Drawing.Rectangle(0, 0, $w, $h)), [Drawing.Imaging.ImageLockMode]::WriteOnly, $bmp.PixelFormat)
[Runtime.InteropServices.Marshal]::Copy([byte[]]$r.ImageData, 0, $bd.Scan0, $w * $h * 2)
$bmp.UnlockBits($bd); $bmp.Save($Png); $bmp.Dispose()
