$a = [Reflection.Assembly]::LoadFrom("e:\cqh\code\code\csharp_sw\reference\SolidWorks.Interop.sldworks.dll")
$t = $a.GetType("SolidWorks.Interop.sldworks.ICosmeticThreadFeatureData")
$t.GetProperties() | ForEach-Object { "$($_.Name) -> $($_.PropertyType.Name)" }
