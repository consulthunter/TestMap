using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TestMap.Services.TestGeneration.Context;

/// <summary>
/// Gives prompts the signatures of constructors as facts. It never suggests which one to call or what to pass.
/// </summary>
public sealed class ConstructorSignatureService : IConstructorSignatureService
{
    private const int MaxTypes = 8;
    private const string NothingListed = "None listed: the method needs no type that this repository declares.";
    private const string NotRead = "None listed: the type's source couldn't be read.";

    private static readonly SymbolDisplayFormat SignatureFormat = new(
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType |
                          SymbolDisplayParameterOptions.IncludeName |
                          SymbolDisplayParameterOptions.IncludeParamsRefOut |
                          SymbolDisplayParameterOptions.IncludeDefaultValue,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                              SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier |
                              SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    public async Task<string> DescribeAsync(
        Document? document,
        string methodName,
        int startLine,
        int endLine,
        string methodSource,
        string containingTypeSource,
        CancellationToken cancellationToken = default)
    {
        var method = document == null
            ? null
            : await FindMethodAsync(document, methodName, startLine, endLine, cancellationToken);

        return method == null
            ? DescribeFromText(methodSource, containingTypeSource)
            : DescribeFromSymbols(method);
    }

    private static async Task<IMethodSymbol?> FindMethodAsync(
        Document document,
        string methodName,
        int startLine,
        int endLine,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var model = await document.GetSemanticModelAsync(cancellationToken);
        if (root == null || model == null) return null;

        var declaration = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(x => string.Equals(x.Identifier.Text, methodName, StringComparison.Ordinal))
            .FirstOrDefault(x =>
            {
                var span = x.GetLocation().GetLineSpan();
                return span.StartLinePosition.Line <= endLine && startLine <= span.EndLinePosition.Line;
            });

        return declaration == null ? null : model.GetDeclaredSymbol(declaration, cancellationToken);
    }

    private static string DescribeFromSymbols(IMethodSymbol method)
    {
        var types = new List<INamedTypeSymbol>();
        if (!method.IsStatic) types.Add(method.ContainingType);
        foreach (var parameter in method.Parameters) AddDeclaredTypes(types, parameter.Type);
        if (!method.IsStatic)
            foreach (var parameter in VisibleConstructors(method.ContainingType).SelectMany(x => x.Parameters))
                AddDeclaredTypes(types, parameter.Type);

        if (types.Count == 0) return NothingListed;

        var lines = types.Take(MaxTypes).SelectMany(DescribeType).ToList();
        if (types.Count > MaxTypes) lines.Add($"{types.Count - MaxTypes} more types aren't listed.");

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Adds the type, and the types it holds (`T?`, `T[]`, `List&lt;T&gt;`), when the repository declares them.</summary>
    private static void AddDeclaredTypes(List<INamedTypeSymbol> types, ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                AddDeclaredTypes(types, array.ElementType);
                return;
            case INamedTypeSymbol named:
                var definition = named.OriginalDefinition;
                if (definition.DeclaringSyntaxReferences.Length > 0 &&
                    definition.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface &&
                    !types.Contains(definition, SymbolEqualityComparer.Default))
                    types.Add(definition);
                foreach (var argument in named.TypeArguments) AddDeclaredTypes(types, argument);
                return;
        }
    }

    private static IEnumerable<string> DescribeType(INamedTypeSymbol type)
    {
        var heading = $"{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} ({DescribeKind(type)})";
        if (type.TypeKind == TypeKind.Interface || type.IsStatic)
            return [$"{heading}: has no constructor"];

        var signatures = VisibleConstructors(type)
            .Concat(type.GetMembers()
                .OfType<IMethodSymbol>()
                .Where(x => x is { IsStatic: true, MethodKind: MethodKind.Ordinary } &&
                            x.DeclaredAccessibility != Accessibility.Private &&
                            SymbolEqualityComparer.Default.Equals(x.ReturnType.OriginalDefinition, type)))
            .Select(DescribeSignature)
            .ToList();
        if (signatures.Count == 0) return [$"{heading}: every constructor is private"];

        var required = type.GetMembers()
            .Where(x => x is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
            .Select(x => x.Name)
            .ToList();
        if (required.Count > 0) signatures.Add($"required members: {string.Join(", ", required)}");

        return new[] { $"{heading}:" }.Concat(signatures.Select(x => $"- {x}"));
    }

    private static IEnumerable<IMethodSymbol> VisibleConstructors(INamedTypeSymbol type)
    {
        return type.InstanceConstructors
            .Where(x => x.DeclaredAccessibility != Accessibility.Private)
            // The compiler writes a copy constructor for every record. No test calls it by name.
            .Where(x => !(x.IsImplicitlyDeclared && x.Parameters.Length == 1 &&
                          SymbolEqualityComparer.Default.Equals(x.Parameters[0].Type, type)))
            .OrderBy(x => x.Parameters.Length);
    }

    private static string DescribeSignature(IMethodSymbol method)
    {
        var accessibility = SyntaxFacts.GetText(method.DeclaredAccessibility);
        var signature = method.ToDisplayString(SignatureFormat);
        return method.MethodKind == MethodKind.Constructor
            ? $"{accessibility} {signature}"
            : $"{accessibility} static {method.ReturnType.ToDisplayString(SignatureFormat)} {signature}";
    }

    private static string DescribeKind(INamedTypeSymbol type)
    {
        var kind = type.TypeKind switch
        {
            TypeKind.Interface => "interface",
            TypeKind.Struct => type.IsRecord ? "record struct" : "struct",
            _ => type.IsRecord ? "record" : "class"
        };
        if (type.TypeKind != TypeKind.Class) return kind;

        return type.IsStatic ? $"static {kind}" : type.IsAbstract ? $"abstract {kind}" : kind;
    }

    private static string DescribeFromText(string methodSource, string containingTypeSource)
    {
        if (SyntaxFactory.ParseMemberDeclaration(methodSource) is MethodDeclarationSyntax method &&
            HasModifier(method.Modifiers, SyntaxKind.StaticKeyword))
            return NothingListed;

        if (SyntaxFactory.ParseMemberDeclaration(containingTypeSource) is not TypeDeclarationSyntax type) return NotRead;

        var name = type.Identifier.Text + type.TypeParameterList;
        var kind = type switch
        {
            RecordDeclarationSyntax record when record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) =>
                "record struct",
            _ => type.Keyword.Text
        };
        if (kind == "interface" || HasModifier(type.Modifiers, SyntaxKind.StaticKeyword))
            return $"{name} ({kind}): has no constructor";

        if (HasModifier(type.Modifiers, SyntaxKind.AbstractKeyword)) kind = $"abstract {kind}";
        var declared = type.Members.OfType<ConstructorDeclarationSyntax>()
            .Where(x => !HasModifier(x.Modifiers, SyntaxKind.StaticKeyword))
            .ToList();
        var signatures = declared
            .Where(x => x.Modifiers.Any(modifier => !modifier.IsKind(SyntaxKind.PrivateKeyword)))
            .OrderBy(x => x.ParameterList.Parameters.Count)
            .Select(x => $"{x.Modifiers} {x.Identifier}{Compact(x.ParameterList)}")
            .ToList();
        if (type.ParameterList != null) signatures.Insert(0, $"public {type.Identifier}{Compact(type.ParameterList)}");
        // Without a constructor of its own, a type gets one from the compiler. A partial type may have it elsewhere.
        else if (declared.Count == 0 && !HasModifier(type.Modifiers, SyntaxKind.PartialKeyword))
            signatures.Add($"public {type.Identifier}()");

        if (signatures.Count > 0)
            return string.Join(Environment.NewLine, new[] { $"{name} ({kind}):" }.Concat(signatures.Select(x => $"- {x}")));

        return declared.Count > 0
            ? $"{name} ({kind}): every constructor is private"
            : $"{name} ({kind}): no constructor in this part of the type";
    }

    private static string Compact(ParameterListSyntax parameters)
    {
        return $"({string.Join(", ", parameters.Parameters.Select(x =>
            x.WithAttributeLists(default).NormalizeWhitespace().ToFullString()))})";
    }

    private static bool HasModifier(SyntaxTokenList modifiers, SyntaxKind kind)
    {
        return modifiers.Any(kind);
    }
}
