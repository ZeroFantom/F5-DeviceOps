# Windows Sound control panel, current interactive user only. Read-only by default.
[CmdletBinding(SupportsShouldProcess)]
param([ValidateSet('Inspect','Hide','Show')][string]$Mode='Inspect')
$ErrorActionPreference='Stop'
if([Environment]::OSVersion.Platform -ne 'Win32NT' -or ![Environment]::UserInteractive -or
   [System.Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0 -or
   [Security.Principal.WindowsIdentity]::GetCurrent().IsSystem){throw 'Run in the Windows user session.'}
$subkey='Software\Microsoft\Multimedia\Audio\DeviceCpl'
$names='ShowHiddenDevices','ShowDisconnectedDevices'
$write=$Mode -ne 'Inspect' -and $PSCmdlet.ShouldProcess("HKCU\$subkey","$Mode disabled and disconnected playback and recording devices")
$key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subkey,$write)
if(!$key){throw 'Open the classic Windows Sound panel once in the target profile, then close it and retry.'}
try{
    $old=@{}
    foreach($name in $names){
        $old[$name]=$key.GetValue($name)
        if($null -ne $old[$name] -and ($key.GetValueKind($name) -ne 'DWord' -or $old[$name] -notin 0,1)){
            throw "Unexpected value for $name"
        }
    }
    if($write){
        $wanted=[int]($Mode -eq 'Show')
        $changed=@()
        try{
            foreach($name in $names){
                if($old[$name] -eq $wanted){continue}
                $key.SetValue($name,$wanted,[Microsoft.Win32.RegistryValueKind]::DWord)
                $changed+=$name
                if($key.GetValue($name) -ne $wanted){throw "Readback failed for $name"}
            }
        }catch{
            foreach($name in $changed){
                if($null -eq $old[$name]){$key.DeleteValue($name,$false)}
                else{$key.SetValue($name,$old[$name],[Microsoft.Win32.RegistryValueKind]::DWord)}
            }
            throw
        }
    }
    foreach($name in $names){
        [pscustomobject]@{Setting=$name;Before=$old[$name];After=$key.GetValue($name)}
    }
}finally{$key.Dispose()}
