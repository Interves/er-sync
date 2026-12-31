param([string]$Tools=$env:BLUEBERRY_ANDROID_TOOLS,[string]$AndroidSdk,[string]$JavaSdk,[ValidateSet('android-arm64','android-x64')][string]$Runtime='android-arm64',[switch]$CompileOnly,[string]$OutputDirectory)
$ErrorActionPreference='Stop'
$work=Join-Path $PSScriptRoot '.build'
$local=Join-Path $work 'android-tools.txt'
if(!$Tools -and (Test-Path -LiteralPath $local)){$Tools=(Get-Content -LiteralPath $local -First 1).Trim()}
if($Tools) {
    $env:DOTNET_ROOT=Join-Path $Tools 'dotnet'
    $dotnet=Join-Path $env:DOTNET_ROOT 'dotnet.exe'
    $env:DOTNET_CLI_HOME=$work
    $env:NUGET_PACKAGES=Join-Path $Tools 'nuget'
    if(!$AndroidSdk){$AndroidSdk=Join-Path $Tools 'sdk'}
    if(!$JavaSdk){$JavaSdk=Join-Path $Tools 'jdk'}
} else {
    $dotnet=(Get-Command dotnet.exe -ErrorAction Stop).Source
    if(!$AndroidSdk){$AndroidSdk=$env:ANDROID_HOME}
    if(!$AndroidSdk){$AndroidSdk=$env:ANDROID_SDK_ROOT}
    if(!$JavaSdk){$JavaSdk=$env:JAVA_HOME}
}
if(!$AndroidSdk -or !$JavaSdk){throw 'Set ANDROID_HOME and JAVA_HOME or pass -AndroidSdk and -JavaSdk. See docs/BUILD.md.'}
$null=New-Item -Force -ItemType Directory -Path $work
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
$env:ANDROID_HOME=$env:ANDROID_SDK_ROOT=$AndroidSdk
$env:JAVA_HOME=$JavaSdk
$env:PATH="$(Split-Path -Parent $dotnet);$env:JAVA_HOME\bin;$AndroidSdk\platform-tools;$env:PATH"
$bt=Join-Path $AndroidSdk 'build-tools/36.0.0'
$project=Join-Path $PSScriptRoot 'android/Berry.Android.csproj'
$extra=@()
if($CompileOnly){$extra+='-t:Compile'}
# Always regenerate the assembly store and its native descriptor table together.
else{$extra+='-t:Rebuild'}
if($Runtime -eq 'android-x64'){$extra+='-p:DefineConstants=BERRY_TEST_PORT'}
& $dotnet build $project -c Release -r $Runtime "-p:AndroidSdkDirectory=$AndroidSdk" "-p:JavaSdkDirectory=$env:JAVA_HOME" -p:NuGetAudit=false -p:AndroidSdkBuildToolsVersion=36.0.0 --ignore-failed-sources @extra
if($LASTEXITCODE){throw 'Android build failed'}
if($CompileOnly){return}
$unsigned=Join-Path $PSScriptRoot "android/bin/Release/net10.0-android36.0/$Runtime/app.berrysync.mobile.apk"
$out=if($Runtime -eq 'android-arm64'){'dist/BlueberrySync/Android'}else{'.build/android-x64'}
$dest=New-Item -Force -ItemType Directory -Path $(if($OutputDirectory){$OutputDirectory}else{Join-Path $PSScriptRoot $out})
$apk=Join-Path $dest.FullName ((-join [char[]](0x84dd,0x8393,0x540c,0x6b65))+'.apk')
$aligned=Join-Path $work "$Runtime-aligned.apk"
& "$bt\zipalign.exe" -P 16 -f 4 $unsigned $aligned
if($LASTEXITCODE){throw 'zipalign failed'}
$private=New-Item -Force -ItemType Directory -Path "$env:LOCALAPPDATA\BlueberrySync\Signing"
$key=Join-Path $private.FullName 'Berry.p12'
$pin=Join-Path $private.FullName 'Berry.dpapi'
$signer=Join-Path $bt 'lib/apksigner.jar'
try {
    if(!(Test-Path $key)){
        if(Test-Path $pin){throw 'Restore original Berry signing key first'}
        $bytes=New-Object byte[] 32
        $rng=[Security.Cryptography.RandomNumberGenerator]::Create()
        try {$rng.GetBytes($bytes)} finally {$rng.Dispose()}
        $env:BERRY_KEYPASS=[BitConverter]::ToString($bytes).Replace('-','')
        & "$env:JAVA_HOME\bin\keytool.exe" -genkeypair -storetype PKCS12 -keystore $key -storepass:env BERRY_KEYPASS -keyalg RSA -keysize 3072 -validity 12000 -alias berry -dname 'CN=Blueberry Sync'
        if($LASTEXITCODE){throw 'Key generation failed'}
        ConvertTo-SecureString $env:BERRY_KEYPASS -AsPlainText -Force | ConvertFrom-SecureString | Set-Content -LiteralPath $pin
    } else {
        $secure=(Get-Content -LiteralPath $pin -Raw).Trim() | ConvertTo-SecureString
        $env:BERRY_KEYPASS=([Net.NetworkCredential]::new('', $secure)).Password
    }
    & "$env:JAVA_HOME\bin\java.exe" -jar $signer sign --v4-signing-enabled false --ks $key --ks-pass env:BERRY_KEYPASS --out $apk $aligned
    if($LASTEXITCODE){throw 'Signing failed'}
} finally {$env:BERRY_KEYPASS=$null}
& "$env:JAVA_HOME\bin\java.exe" -jar $signer verify $apk
if($LASTEXITCODE){throw 'Signature invalid'}
Get-Item $apk | Select-Object FullName,Length
