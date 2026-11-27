using System.Text.Json.Serialization;

namespace Lectio.Abstractions;

/// <summary>
/// Polymorphic base record for structured content blocks inside a <see cref="DocumentSection"/>.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(HeadingBlock), "heading")]
[JsonDerivedType(typeof(ParagraphBlock), "paragraph")]
[JsonDerivedType(typeof(TableBlock), "table")]
[JsonDerivedType(typeof(ImageBlock), "image")]
[JsonDerivedType(typeof(CodeBlock), "code")]
public abstract record DocumentBlock
{
}
