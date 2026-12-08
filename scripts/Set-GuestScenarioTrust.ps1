# Run locally from an elevated 64-bit PowerShell; never distribute the private signing key.
[CmdletBinding(SupportsShouldProcess=$true)]
param([Parameter(Mandatory=$true)][string]$PublicKeyFile,[switch]$Replace)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Administrator elevation required.'}
$info=Get-Item -LiteralPath $PublicKeyFile
if($info.PSIsContainer -or $info.Length -lt 1 -or $info.Length -gt 4096){throw 'Invalid public key file size.'}
$settings=[System.Xml.XmlReaderSettings]::new()
$settings.DtdProcessing=[System.Xml.DtdProcessing]::Prohibit
$settings.XmlResolver=$null
$settings.MaxCharactersInDocument=4096
$reader=[System.Xml.XmlReader]::Create($info.FullName,$settings)
try{$xml=[System.Xml.XmlDocument]::new();$xml.XmlResolver=$null;$xml.Load($reader)}finally{$reader.Dispose()}
$el=$xml.DocumentElement
if($el.Name -cne 'RSAKeyValue' -or $el.Attributes.Count -ne 0 -or $el.ChildNodes.Count -ne 2){throw 'Public RSA XML only.'}
foreach($child in $el.ChildNodes){if($child.NodeType -ne [System.Xml.XmlNodeType]::Element -or $child.Attributes.Count -ne 0 -or $child.Name -cnotin @('Modulus','Exponent') -or $child.ChildNodes.Count -ne 1 -or $child.FirstChild.NodeType -ne [System.Xml.XmlNodeType]::Text){throw 'Invalid public key field.'}}
if($el.SelectNodes('Modulus').Count -ne 1 -or $el.SelectNodes('Exponent').Count -ne 1){throw 'Invalid public key fields.'}
$par=[System.Security.Cryptography.RSAParameters]::new()
$par.Modulus=[Convert]::FromBase64String($el.SelectSingleNode('Modulus').InnerText)
$par.Exponent=[Convert]::FromBase64String($el.SelectSingleNode('Exponent').InnerText)
$rsa=[System.Security.Cryptography.RSA]::Create()
try{$rsa.ImportParameters($par);if($rsa.KeySize -lt 3072 -or $rsa.KeySize -gt 4096){throw 'RSA 3072–4096 bits required.'};$public=$rsa.ToXmlString($false)}finally{$rsa.Dispose()}
$base=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
try{
 $path='SOFTWARE\F5DeviceOpsGuestScenarioTrust'
 $old=$base.OpenSubKey($path,$false)
 if($old){try{$prior=$old.GetValue('PublicKey')}finally{$old.Dispose()};if($prior -and $prior -cne $public -and -not $Replace){throw 'Trust key already exists. Review the new fingerprint and use -Replace explicitly.'}}
 $sha=[Security.Cryptography.SHA256]::Create()
 try{$fingerprint=([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($public)))).Replace('-','')}finally{$sha.Dispose()}
 Write-Host "Public key SHA-256: $fingerprint"
 if($PSCmdlet.ShouldProcess("HKLM\$path",'Provision independently trusted public key')){
  $key=$base.CreateSubKey($path)
  try{
   $acl=[Security.AccessControl.RegistrySecurity]::new()
   $acl.SetAccessRuleProtection($true,$false)
   $admins=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
   $acl.SetOwner($admins)
   foreach($sid in @('S-1-5-18','S-1-5-32-544','S-1-5-32-545')){
    $rights=if($sid -eq 'S-1-5-32-545'){[Security.AccessControl.RegistryRights]::ReadKey}else{[Security.AccessControl.RegistryRights]::FullControl}
    $acl.AddAccessRule([Security.AccessControl.RegistryAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),$rights,[Security.AccessControl.InheritanceFlags]::None,[Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
   }
   $key.SetAccessControl($acl)
   $key.SetValue('PublicKey',$public,[Microsoft.Win32.RegistryValueKind]::String)
  }finally{$key.Dispose()}
 }
}finally{$base.Dispose()}
