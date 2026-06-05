using System;
using System.Linq;
using System.Reflection;

class P
{
    static void Main()
    {
        var asm = Assembly.LoadFrom(@"e:\cqh\code\code\csharp_sw\reference\SolidWorks.Interop.sldworks.dll");
        var t = asm.GetType("SolidWorks.Interop.sldworks.IBody2");
        foreach (var m in new[] { "HideBody", "Hide", "Display", "Display3" })
        {
            Console.WriteLine("=== " + m + " ===");
            foreach (var mi in t.GetMethods().Where(x => x.Name == m))
            {
                Console.WriteLine(mi);
            }
        }
    }
}
