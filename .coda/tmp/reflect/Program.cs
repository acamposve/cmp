using System;
using System.Linq;
using System.Reflection;

var asm = Assembly.LoadFrom(@"C:\projects\cmp\src\modules\Companies\Cmp.Modules.Companies.PublicApi\bin\Debug\net10.0\Cmp.Modules.Companies.PublicApi.dll");
foreach (var t in asm.GetTypes().Where(t => t.IsVisible && t.IsClass))
{
    var clone = t.GetMethod("<Clone>$", BindingFlags.NonPublic | BindingFlags.Instance);
    Console.WriteLine($"{t.Name}: clone={(clone != null)} declared={(t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))}");
    foreach (var m in t.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        Console.WriteLine($"  method: {m.Name}");
    foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        Console.WriteLine($"  {p.Name}: setPublic={(p.SetMethod?.IsPublic)}");
}
