// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace xgScriptAnalyzer
{
    // Warns about functions of dispatch groups that are Parallel in any Dispatch Graph of the project (.xgx assets), and that
    // write what other instances or functions may use at the same time. Looks at the function and at the functions of its own class it calls.
    //   XGD001: a static field or property. XGD002: a field or property of another component.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ParallelGroupAnalyzer : DiagnosticAnalyzer
    {
        private const string Category = "XGE.Dispatch";
        private const string DefaultGroup = "Default";
        private const string GraphExtension = ".xgx";

        private static readonly DiagnosticDescriptor _staticWrite = new("XGD001", "Static write in a parallel group",
            "{0} writes the static {1}, but the group {2} is Parallel in {3}: several threads may write it at once. Use a field of the component, or turn Parallel off.", Category, DiagnosticSeverity.Warning, true);
        private static readonly DiagnosticDescriptor _otherWrite = new("XGD002", "Write to another component in a parallel group",
            "{0} writes {1} of another component, but the group {2} is Parallel in {3}: that component may be in use on another thread. Use Dispatch.Call, or turn Parallel off.", Category, DiagnosticSeverity.Warning, true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(_staticWrite, _otherWrite);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                Dictionary<string, SortedSet<string>> parallel = ParallelGroups(start.Options.AdditionalFiles, start.CancellationToken);
                if (parallel.Count == 0)
                    return;
                start.RegisterSymbolAction(symbol =>
                {
                    IMethodSymbol method = (IMethodSymbol)symbol.Symbol;
                    if (IsUpdate(method) && GroupOf(method) is { } group && parallel.TryGetValue(group, out SortedSet<string>? graphs))
                        new Walk(symbol, method, group, Names(graphs)).Run();
                }, SymbolKind.Method);
            });
        }

        private static string Names(SortedSet<string> graphs) =>
            string.Join(", ", graphs.Take(3)) + (graphs.Count > 3 ? $" and {graphs.Count - 3} more" : string.Empty);

        // The Parallel groups and the names of the graphs they are Parallel in.
        private static Dictionary<string, SortedSet<string>> ParallelGroups(ImmutableArray<AdditionalText> files, CancellationToken cancel)
        {
            Dictionary<string, SortedSet<string>> parallel = new(StringComparer.Ordinal);
            foreach (AdditionalText file in files)
            {
                if (!string.Equals(Path.GetExtension(file.Path), GraphExtension, StringComparison.OrdinalIgnoreCase) || file.GetText(cancel)?.ToString() is not { Length: > 0 } text)
                    continue;
                try
                {
                    using JsonDocument document = JsonDocument.Parse(text);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                        continue;
                    foreach (JsonProperty flow in document.RootElement.EnumerateObject())
                    {
                        if (flow.Value.ValueKind != JsonValueKind.Array)
                            continue;
                        foreach (JsonElement entry in flow.Value.EnumerateArray())
                            if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("Parallel", out JsonElement on) && on.ValueKind == JsonValueKind.True
                                && entry.TryGetProperty("Name", out JsonElement name) && name.ValueKind == JsonValueKind.String && name.GetString() is { } group && group != DefaultGroup)
                            {
                                if (!parallel.TryGetValue(group, out SortedSet<string>? graphs))
                                    parallel[group] = graphs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                                graphs.Add(Path.GetFileNameWithoutExtension(file.Path));
                            }
                    }
                }
                catch (JsonException)
                {
                }
            }
            return parallel;
        }

        // The functions a Parallel group runs on workers: OnUpdate, [Tick] and OnDataUpdate.
        private static bool IsUpdate(IMethodSymbol method)
        {
            if (method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "xg.TickAttribute"))
                return true;
            string name = method.Name.Substring(method.Name.LastIndexOf('.') + 1);
            string? wanted = name switch { "OnUpdate" => "IComponentUpdate", "OnDataUpdate" => "IComponentDataUpdate", _ => null };
            return wanted is not null && method.IsStatic && method.ContainingType.AllInterfaces.Any(i => i.Name == wanted && i.IsGenericType && i.ContainingNamespace?.ToDisplayString() == "xg");
        }

        // The function's own group, or its class's, one of its bases' or the class's around it.
        private static string? GroupOf(IMethodSymbol method)
        {
            if (Named(method) is { } own)
                return own;
            for (INamedTypeSymbol? outer = method.ContainingType; outer is not null; outer = outer.ContainingType)
                for (INamedTypeSymbol? type = outer; type is not null; type = type.BaseType)
                    if (Named(type) is { } group)
                        return group;
            return null;
        }

        private static string? Named(ISymbol symbol) =>
            symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "xg.DispatchGroupAttribute")?.ConstructorArguments.FirstOrDefault().Value as string;

        private sealed class Walk(SymbolAnalysisContext context, IMethodSymbol function, string group, string graphs)
        {
            private readonly HashSet<ISymbol> _seen = new(SymbolEqualityComparer.Default);
            private readonly string _name = $"{function.ContainingType.Name}.{function.Name.Substring(function.Name.LastIndexOf('.') + 1)}";

            public void Run() => Read(function);

            private void Read(IMethodSymbol method)
            {
                if (!_seen.Add(method.OriginalDefinition))
                    return;
                foreach (SyntaxReference reference in method.DeclaringSyntaxReferences)
                {
                    SyntaxNode syntax = reference.GetSyntax(context.CancellationToken);
#pragma warning disable RS1030
                    IOperation? body = context.Compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax, context.CancellationToken);
#pragma warning restore RS1030
                    if (body is not null)
                        foreach (IOperation operation in body.DescendantsAndSelf())
                            Look(operation, method);
                }
            }

            private void Look(IOperation operation, IMethodSymbol method)
            {
                switch (operation)
                {
                    case IAssignmentOperation assignment:
                        Written(assignment.Target, method);
                        break;
                    case IIncrementOrDecrementOperation increment:
                        Written(increment.Target, method);
                        break;
                    case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument when !IsAtomic(argument):
                        Written(argument.Value, method);
                        break;
                    case IInvocationOperation call when SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType?.OriginalDefinition, function.ContainingType.OriginalDefinition)
                        && !call.TargetMethod.IsAbstract:
                        Read(call.TargetMethod.OriginalDefinition);
                        break;
                }
            }

            private static bool IsAtomic(IArgumentOperation argument) =>
                argument.Parent is IInvocationOperation { TargetMethod.ContainingType: { } type } && type.ToDisplayString() is "System.Threading.Interlocked" or "System.Threading.Volatile";

            private void Written(IOperation target, IMethodSymbol method)
            {
                if (target is ITupleOperation tuple)
                {
                    foreach (IOperation element in tuple.Elements)
                        Written(element, method);
                    return;
                }
                // A write into a struct or an array element changes what holds it.
                IOperation at = target;
                while (true)
                {
                    if (at is IArrayElementReferenceOperation element)
                        at = element.ArrayReference;
                    else if (at is IMemberReferenceOperation { Instance: { Type.IsValueType: true } holder } and (IFieldReferenceOperation or IPropertyReferenceOperation))
                        at = holder;
                    else if (at is IParenthesizedOperation parenthesized)
                        at = parenthesized.Operand;
                    else
                        break;
                }
                if (at is not IMemberReferenceOperation { Member: IFieldSymbol or IPropertySymbol } member || IsLocked(target))
                    return;
                if (member.Member.IsStatic)
                {
                    if (!member.Member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ThreadStaticAttribute"))
                        Report(_staticWrite, target, $"{member.Member.ContainingType.Name}.{member.Member.Name}");
                }
                else if (member.Instance is { Type: { } type } instance && IsComponent(type) && !IsOwn(instance, method))
                    Report(_otherWrite, target, $"{type.Name}.{member.Member.Name}");
            }

            private void Report(DiagnosticDescriptor rule, IOperation at, string what) => context.ReportDiagnostic(Diagnostic.Create(rule, at.Syntax.GetLocation(), _name, what, group, graphs));

            private static bool IsLocked(IOperation operation)
            {
                for (IOperation? at = operation; at is not null; at = at.Parent)
                    if (at is ILockOperation)
                        return true;
                return false;
            }

            private static bool IsComponent(ITypeSymbol type) => type.TypeKind == TypeKind.Class && type.AllInterfaces.Any(i => i.ToDisplayString() == "xg.IComponent");

            // this, the component an update function gets, or a local set to one of them.
            private bool IsOwn(IOperation instance, IMethodSymbol method)
            {
                while (instance is IConversionOperation conversion)
                    instance = conversion.Operand;
                return instance switch
                {
                    IInstanceReferenceOperation => true,
                    IParameterReferenceOperation parameter => parameter.Parameter.Ordinal == 0 && method.IsStatic && SymbolEqualityComparer.Default.Equals(parameter.Type, function.ContainingType),
                    ILocalReferenceOperation local => local.Local.DeclaringSyntaxReferences.Select(r => local.SemanticModel?.GetOperation(r.GetSyntax(context.CancellationToken)))
                        .OfType<IVariableDeclaratorOperation>().Any(d => d.GetVariableInitializer()?.Value is { } value && (value is IObjectCreationOperation || IsOwn(value, method))),
                    IObjectCreationOperation => true,
                    _ => false,
                };
            }
        }
    }
}
