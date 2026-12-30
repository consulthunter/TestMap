using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TestMap.Services.StaticAnalysis;

/// <summary>
/// The compiler's id of a type, such as <c>T:Shop.Order.Line`1</c>. It has the types around a nested one and the number of
/// type parameters, so two types of a project never share it. The parts of a partial type do.
/// </summary>
internal static class TypeId
{
    private const string Prefix = "T:";

    /// <summary>The name with namespace and outer types, without the numbers of type parameters: <c>Shop.Order.Line</c>.</summary>
    /// <param name="id">Empty for a row that was made without one. Then the namespace and the name have to do.</param>
    public static string FullName(string id, string @namespace, string name)
    {
        if (!id.StartsWith(Prefix, StringComparison.Ordinal))
            return string.IsNullOrWhiteSpace(@namespace) ? name : $"{@namespace}.{name}";

        return string.Join('.', id[Prefix.Length..].Split('.').Select(part => part.Split('`')[0]));
    }

    /// <summary>The name as it is in the build output, with a dot before a nested type: <c>Shop.Order.Line`1</c>.</summary>
    public static string MetadataName(string id, string @namespace, string name)
    {
        return id.StartsWith(Prefix, StringComparison.Ordinal) ? id[Prefix.Length..] : FullName(id, @namespace, name);
    }

    /// <summary>The same id from the text alone, for a file that no project was loaded for.</summary>
    public static string Of(BaseTypeDeclarationSyntax declaration)
    {
        var parts = declaration.AncestorsAndSelf()
            .Select(node => node switch
            {
                TypeDeclarationSyntax { TypeParameterList.Parameters.Count: > 0 and var count } type =>
                    $"{type.Identifier.ValueText}`{count}",
                BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
                BaseNamespaceDeclarationSyntax space => string.Concat(space.Name.ToString().Where(x => !char.IsWhiteSpace(x) && x != '@')),
                _ => null
            })
            .OfType<string>()
            .Reverse();
        return Prefix + string.Join('.', parts);
    }

    /// <summary>The type with this id, else the first with the name: an edit can move a class, and an id can be missing.</summary>
    public static T? Find<T>(SyntaxNode root, string id, string name) where T : BaseTypeDeclarationSyntax
    {
        var named = root.DescendantNodes().OfType<T>().Where(x => x.Identifier.Text == name).ToList();
        return named.FirstOrDefault(x => id.Length > 0 && Of(x) == id) ?? named.FirstOrDefault();
    }
}
