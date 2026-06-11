using System;
using System.Linq;
using System.Reflection;

class P
{
    static void Main()
    {
        var asm = Assembly.LoadFrom(@"E:\code\code\csharp_sw\reference\SolidWorks.Interop.sldworks.dll");
        var t = asm.GetType("SolidWorks.Interop.sldworks.IFeature");
        foreach (var m in t.GetMethods().Select(x => x.Name).Distinct().OrderBy(x => x))
        {
            if (m.Contains("ID") || m.Contains("Compress") || m.Contains("Chamfer"))
            {
                Console.WriteLine(m);
            }
        }
    }
}
