param([string]$AndroidSdk=$env:ANDROID_HOME,[string]$AvdHome="$PSScriptRoot\..\.build\avd")
$ErrorActionPreference='Stop'
if(!$AndroidSdk){$AndroidSdk=$env:ANDROID_SDK_ROOT}
if(!$AndroidSdk){throw 'Set ANDROID_HOME or pass -AndroidSdk.'}
$env:ANDROID_SDK_ROOT=$env:ANDROID_HOME=$AndroidSdk
$env:ANDROID_AVD_HOME=$env:ANDROID_EMULATOR_HOME=(New-Item -Force -ItemType Directory -Path $AvdHome).FullName
$avd=(New-Item -Force -ItemType Directory "$env:ANDROID_AVD_HOME\berry.avd").FullName
@('avd.ini.encoding=UTF-8',"path=$avd",'target=android-34') | Set-Content "$env:ANDROID_AVD_HOME\berry.ini" -Encoding ascii
@'
AvdId=berry
avd.ini.displayname=BlueberrySync-Test
abi.type=x86_64
hw.cpu.arch=x86_64
hw.cpu.ncore=4
hw.ramSize=2560
hw.gpu.enabled=yes
hw.gpu.mode=swiftshader_indirect
hw.keyboard=yes
hw.mainKeys=no
hw.lcd.density=320
hw.lcd.width=800
hw.lcd.height=1664
hw.device.name=pixel_5
disk.dataPartition.size=4294967296
hw.audioInput=no
hw.audioOutput=no
hw.camera.back=none
hw.camera.front=none
image.sysdir.1=system-images/android-34/default/x86_64/
tag.id=default
tag.display=Default
PlayStore.enabled=false
skin.dynamic=yes
showDeviceFrame=no
runtime.network.speed=full
'@ | Set-Content "$avd\config.ini" -Encoding ascii
& "$env:ANDROID_HOME\emulator\emulator.exe" -avd berry -no-window -no-snapshot -no-audio -no-boot-anim -port 5592 -gpu swiftshader_indirect -no-metrics
