$asm = [Reflection.Assembly]::LoadFrom('e:\code\code\csharp_sw\reference\SolidWorks.Interop.swconst.dll')
foreach ($t in $asm.GetExportedTypes()) {
    if ($t.Name -like '*swUserPreferenceToggle*' -or $t.Name -like '*swUserPreferenceInteger*' -or $t.Name -like '*swUserPreferenceString*') {
        foreach ($f in $t.GetFields('Public,Static')) {
            if ($f.Name -like '*Step*') {
                Write-Output ("{0}.{1} = {2}" -f $t.Name, $f.Name, $f.GetValue($null))
            }
        }
    }
}
