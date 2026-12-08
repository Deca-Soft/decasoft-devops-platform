using System.Reflection;
using System.Reflection.Emit;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.ArchitectureTests.Probes;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A published session end signs out every circuit of the user in the process, so only the service that ended the sessions in
/// the database may publish one; and only the circuit's authentication state provider may hear it. Reads the compiled IL of
/// every production assembly, so a call from a lambda or an async method counts for the type that wrote it.
/// </summary>
[TestClass]
public sealed class SessionEndPublishingTests
{
    private const string Provider = "Decasoft.DevOpsPlatform.Hosts.Web.SessionAuthenticationStateProvider";

    private static readonly Dictionary<short, OpCode> OneByte = OpCodesWhere(code => code.Size == 1);
    private static readonly Dictionary<short, OpCode> TwoByte = OpCodesWhere(code => code.Size == 2);

    [TestMethod]
    public void OnlyUserSessionsPublishesASessionEnd()
    {
        var publishers = CallersAmong(ProductionAssemblies(), nameof(SessionEndNotifier.Publish));

        Assert.AreEqual(typeof(UserSessions).FullName, Assert.ContainsSingle(publishers), $"Publishers found: {string.Join(", ", publishers)}.");
    }

    [TestMethod]
    public void OnlyTheCircuitsAuthenticationStateProviderSubscribes()
    {
        var subscribers = CallersAmong(ProductionAssemblies(), nameof(SessionEndNotifier.Subscribe));

        Assert.AreEqual(Provider, Assert.ContainsSingle(subscribers), $"Subscribers found: {string.Join(", ", subscribers)}.");
    }

    [TestMethod]
    public void TheCheckFindsACallInALambdaAndInAnAsyncMethod()
    {
        Assembly[] probes = [typeof(SessionEndProbe).Assembly];

        Assert.AreEqual(typeof(SessionEndProbe).FullName, Assert.ContainsSingle(CallersAmong(probes, nameof(SessionEndNotifier.Publish))));
        Assert.AreEqual(typeof(SessionEndProbe).FullName, Assert.ContainsSingle(CallersAmong(probes, nameof(SessionEndNotifier.Subscribe))));
    }

    private static Assembly[] ProductionAssemblies()
    {
        var assemblies = Directory.EnumerateFiles(AppContext.BaseDirectory, "Decasoft.DevOpsPlatform.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name != typeof(SessionEndPublishingTests).Assembly.GetName().Name)
            .Select(name => Assembly.Load(name!))
            .ToArray();
        Assert.IsTrue(assemblies.Contains(typeof(UserSessions).Assembly) && assemblies.Any(a => a.GetType(Provider) is not null), "The production assemblies were not found.");
        return assemblies;
    }

    private static string[] CallersAmong(IEnumerable<Assembly> assemblies, string notifierMethod) =>
        [.. assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)).Any(method => Calls(method, notifierMethod)))
            .Select(Outermost)
            .Select(type => type.FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static Type Outermost(Type type)
    {
        while (type.DeclaringType is { } declaring)
        {
            type = declaring;
        }

        return type;
    }

    // Walks the method body's opcodes and resolves every method operand: call, callvirt, newobj and ldftn (a method group).
    private static bool Calls(MethodBase method, string notifierMethod)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il)
        {
            return false;
        }

        var position = 0;
        while (position < il.Length)
        {
            var code = il[position] == 0xFE ? TwoByte[(short)(0xFE00 | il[position + 1])] : OneByte[il[position]];
            position += code.Size;
            if (code.OperandType == OperandType.InlineMethod
                && method.Module.ResolveMethod(
                    BitConverter.ToInt32(il, position),
                    method.DeclaringType is { IsGenericType: true } type ? type.GetGenericArguments() : null,
                    method.IsGenericMethod ? method.GetGenericArguments() : null) is { } called
                && called.DeclaringType == typeof(SessionEndNotifier)
                && called.Name == notifierMethod)
            {
                return true;
            }

            position += OperandSize(code, il, position);
        }

        return false;
    }

    private static int OperandSize(OpCode code, byte[] il, int position) => code.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
        _ => 4,
    };

    private static Dictionary<short, OpCode> OpCodesWhere(Func<OpCode, bool> predicate) =>
        typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (OpCode)field.GetValue(null)!)
            .Where(predicate)
            .ToDictionary(code => code.Value);
}
