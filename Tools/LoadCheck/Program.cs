// Loads a BSFR.dll against one game version's assemblies and JIT-compiles every method, to catch members that
// don't exist in that version before the game does. Usage: dotnet LoadCheck.dll <BSFR.dll> <game folder> <extra dir>...
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

string dll = Path.GetFullPath(args[0]);
var dirs = new List<string> { Path.Combine(args[1], "Beat Saber_Data", "Managed"), Path.Combine(args[1], "Libs"), Path.Combine(args[1], "Plugins"), Path.GetDirectoryName(dll)! };
dirs.AddRange(args.Skip(2));
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
    dirs.Select(d => Path.Combine(d, name.Name + ".dll")).Where(File.Exists).Select(ctx.LoadFromAssemblyPath).FirstOrDefault();

Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
int failures = 0, methods = 0;
Type[] types;
try
{
    types = assembly.GetTypes();
}
catch (ReflectionTypeLoadException e)
{
    foreach (var le in e.LoaderExceptions) Console.WriteLine("TYPE LOAD: " + le?.Message);
    return 1;
}

foreach (Type type in types)
{
    foreach (MethodBase method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                 .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
    {
        if (method.IsAbstract || method.ContainsGenericParameters || type.ContainsGenericParameters)
        {
            continue;
        }

        methods++;
        try
        {
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
        catch (Exception e)
        {
            failures++;
            Console.WriteLine($"FAIL {type.FullName}.{method.Name}: {e.GetType().Name}: {e.Message}");
        }
    }
}

Console.WriteLine($"{types.Length} types, {methods} methods compiled, {failures} failures");
return failures == 0 ? 0 : 1;
