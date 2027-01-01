using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Skan.Tests;

/// <summary>What others build on is written down in <c>docs/api</c>. A change of it must be meant: the test shows it, and setting SKAN_WRITE_API=1 writes the files anew.</summary>
public class PublicApiTests
{
    [Theory]
    [InlineData("Skan")]
    [InlineData("Skan.Extensions.AI")]
    [InlineData("Skan.DataIngestion")]
    public void The_public_api_is_the_one_that_was_written_down(string name)
    {
        var file = Path.Combine(Folder(), name + ".txt");
        var now = ApiText.Of(Assembly.Load(name));
        if (Environment.GetEnvironmentVariable("SKAN_WRITE_API") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, now);
        }
        Assert.True(File.Exists(file), $"{file} is missing");
        var before = File.ReadAllText(file).ReplaceLineEndings("\n").Split('\n');
        var after = now.Split('\n');
        Assert.True(before.SequenceEqual(after), "Gone:\n" + string.Join('\n', before.Except(after).Take(40)) + "\nNew:\n" + string.Join('\n', after.Except(before).Take(40)));
    }

    private static string Folder([CallerFilePath] string here = "")
    {
        // Release builds replace the folders of this machine, so the way up is looked for from the program as well.
        foreach (var start in new[] { Path.GetDirectoryName(here) ?? "", AppContext.BaseDirectory })
            for (var at = start; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
                if (File.Exists(Path.Combine(at, "Skan.slnx"))) return Path.Combine(at, "docs", "api");
        return Path.Combine(AppContext.BaseDirectory, "docs", "api");
    }
}

/// <summary>Writes the public types of a library with all that can be reached of them, in an order that does not depend on the compiler.</summary>
internal static class ApiText
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly NullabilityInfoContext Nullability = new();

    public static string Of(Assembly library)
    {
        var text = new StringBuilder();
        foreach (var type in library.GetExportedTypes().OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            text.Append(Head(type)).Append('\n');
            foreach (var member in Members(type).Distinct().Order(StringComparer.Ordinal)) text.Append("    ").Append(member).Append('\n');
            text.Append('\n');
        }
        return text.ToString();
    }

    private static string Head(Type type)
    {
        var kind = type.IsEnum ? "enum" : typeof(Delegate).IsAssignableFrom(type) ? "delegate" : type.IsInterface ? "interface"
            : type.IsValueType ? "struct" : type.IsAbstract && type.IsSealed ? "static class" : type.IsAbstract ? "abstract class" : type.IsSealed ? "sealed class" : "class";
        if (type.IsValueType && !type.IsEnum && type.IsDefined(typeof(IsReadOnlyAttribute), false)) kind = "readonly struct";
        if (type.GetMethod("<Clone>$", All) is not null) kind = kind.Replace("class", "record");
        List<string> bases = [];
        if (type.BaseType is { } b && b != typeof(object) && b != typeof(ValueType) && b != typeof(Enum) && b != typeof(MulticastDelegate)) bases.Add(Name(b));
        if (type.IsEnum) { if (Enum.GetUnderlyingType(type) != typeof(int)) bases.Add(Name(Enum.GetUnderlyingType(type))); }
        else bases.AddRange(type.GetInterfaces().Where(i => i.IsPublic || i.IsNestedPublic).Except(type.BaseType?.GetInterfaces() ?? []).Select(i => Name(i)).Order(StringComparer.Ordinal));
        return $"{kind} {type.Namespace}.{Name(type)}{(bases.Count > 0 ? " : " + string.Join(", ", bases) : "")}";
    }

    private static IEnumerable<string> Members(Type type)
    {
        if (type.IsEnum)
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static)) yield return $"{field.Name} = {Convert.ToInt64(field.GetRawConstantValue())}";
            yield break;
        }
        foreach (var constructor in type.GetConstructors(All)) if (IsSeen(constructor)) yield return $"{Access(constructor)}{Plain(type.Name)}({Parameters(constructor)})";
        foreach (var field in type.GetFields(All))
            if (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly) yield return $"{(field.IsPublic ? "" : "protected ")}{(field.IsLiteral ? "const " : field.IsStatic ? "static readonly " : "")}{Name(field.FieldType, Nullability.Create(field))} {field.Name}";
        foreach (var property in type.GetProperties(All))
        {
            var (get, set) = (property.GetMethod, property.SetMethod);
            if (get is not null && !IsSeen(get)) get = null;
            if (set is not null && !IsSeen(set)) set = null;
            if (get is null && set is null) continue;
            var isInit = set?.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) == true;
            var index = property.GetIndexParameters();
            yield return $"{Access(get ?? set!)}{(property.IsDefined(typeof(RequiredMemberAttribute), false) ? "required " : "")}{Name(property.PropertyType, Nullability.Create(property))} {(index.Length > 0 ? $"this[{string.Join(", ", index.Select(Parameter))}]" : property.Name)} {{ {(get is null ? "" : "get; ")}{(set is null ? "" : isInit ? "init; " : "set; ")}}}";
        }
        foreach (var e in type.GetEvents(All)) if (e.AddMethod is { } add && IsSeen(add)) yield return $"{Access(add)}event {Name(e.EventHandlerType!)} {e.Name}";
        foreach (var method in type.GetMethods(All))
        {
            if (!IsSeen(method) || method.IsSpecialName && !method.Name.StartsWith("op_", StringComparison.Ordinal) || method.Name.Contains('<')) continue;
            if (method.IsDefined(typeof(CompilerGeneratedAttribute), false) && method.Name is not "Deconstruct") continue; // what the compiler writes for every record
            var own = method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(a => a.Name))}>" : "";
            yield return $"{Access(method)}{Name(method.ReturnType, Nullability.Create(method.ReturnParameter))} {method.Name}{own}({(method.IsDefined(typeof(ExtensionAttribute), false) ? "this " : "")}{Parameters(method)})";
        }
    }

    private static bool IsSeen(MethodBase method) => method.IsPublic || (method.IsFamily || method.IsFamilyOrAssembly) && method.DeclaringType is { IsSealed: false };

    private static string Access(MethodBase method) =>
        (method.IsPublic ? "" : "protected ") + (method.IsStatic ? "static " : method.DeclaringType!.IsInterface ? "" : method is MethodInfo { IsAbstract: true } ? "abstract "
            : method is MethodInfo { IsVirtual: true, IsFinal: false } m ? m.GetBaseDefinition() != m ? "override " : "virtual " : "");

    private static string Parameters(MethodBase method) => string.Join(", ", method.GetParameters().Select(Parameter));

    private static string Parameter(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        var way = !type.IsByRef ? "" : parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref ";
        var value = !parameter.HasDefaultValue ? "" : " = " + parameter.DefaultValue switch
        {
            null => type.IsValueType && Nullable.GetUnderlyingType(type) is null ? "default" : "null",
            string s => $"\"{s}\"",
            bool b => b ? "true" : "false",
            IFormattable f => (type.IsEnum ? type.Name + "." : "") + f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            var other => other.ToString(),
        };
        return $"{(parameter.IsDefined(typeof(ParamArrayAttribute), false) ? "params " : "")}{way}{Name(type.IsByRef ? type.GetElementType()! : type, Nullability.Create(parameter))} {parameter.Name}{value}";
    }

    private static string Plain(string name) => name.IndexOf('`') is > 0 and var at ? name[..at] : name;

    private static string Name(Type type, NullabilityInfo? info = null)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner) return Name(inner) + "?";
        var mark = info is not null && !type.IsValueType && info.ReadState == NullabilityState.Nullable ? "?" : "";
        if (type.IsGenericParameter) return type.Name + mark;
        if (type.IsArray) return Name(type.GetElementType()!, info?.ElementType) + "[]" + mark;
        var name = type switch
        {
            _ when type == typeof(string) => "string", _ when type == typeof(int) => "int", _ when type == typeof(bool) => "bool", _ when type == typeof(long) => "long", _ when type == typeof(double) => "double",
            _ when type == typeof(float) => "float", _ when type == typeof(byte) => "byte", _ when type == typeof(char) => "char", _ when type == typeof(decimal) => "decimal", _ when type == typeof(object) => "object", _ when type == typeof(void) => "void",
            _ => Plain(type.Name),
        };
        if (type.IsNested) name = Name(type.DeclaringType!) + "." + name;
        if (!type.IsGenericType) return name + mark;
        var arguments = type.GetGenericArguments();
        return $"{name}<{string.Join(", ", arguments.Select((a, i) => Name(a, info is not null && i < info.GenericTypeArguments.Length ? info.GenericTypeArguments[i] : null)))}>{mark}";
    }
}
