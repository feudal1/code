using System;
using System.Linq;
using System.Reflection;

class P
{
    static void Main()
    {
        var asm = Assembly.LoadFrom(@"E:\code\code\csharp_sw\reference\SolidWorks.Interop.sldworks.dll");
        foreach (var tn in new[]
        {
            "SolidWorks.Interop.sldworks.IModelDoc2",
            "SolidWorks.Interop.sldworks.IModelDocExtension",
            "SolidWorks.Interop.sldworks.IFeature",
        })
        {
            var t = asm.GetType(tn);
            Console.WriteLine("=== " + tn + " ===");
            foreach (var m in t.GetMethods().Select(x => x.Name).Distinct().OrderBy(x => x))
            {
                if (m.Contains("Visib") || m.Contains("Hide") || m.Contains("Show") || m.Contains("Blank") || m.Contains("Sketch"))
                    Console.WriteLine(m);
            }
            foreach (var p in t.GetProperties())
            {
                if (p.Name.Contains("Visib") || p.Name.Contains("Hide") || p.Name.Contains("Show") || p.Name.Contains("Blank"))
                    Console.WriteLine("PROP " + p.Name + " write=" + p.CanWrite);
            }
        }
    }
}
