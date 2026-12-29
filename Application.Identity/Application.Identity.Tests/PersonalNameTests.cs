using Application.Identity.Contracts;
using Application.Identity.Services;

namespace Application.Identity.Tests;

public sealed class PersonalNameTests
{
    [Theory]
    [InlineData("A")]
    [InlineData("李")]
    [InlineData(" José ")]
    [InlineData("Jose\u0301")]
    [InlineData("O’Neil")]
    [InlineData("D'Angelo")]
    [InlineData("Anne-Marie")]
    [InlineData("عبد الله")]
    [InlineData("किरण")]
    public void AllowsInternationalNames(string name) => Assert.True(new PersonalNameAttribute().IsValid(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A1")]
    [InlineData("-Anne")]
    [InlineData("Anne'")]
    [InlineData("A.B")]
    [InlineData("A\tB")]
    [InlineData("\u0301")]
    public void RejectsInvalidRequiredNames(string? name) => Assert.False(new PersonalNameAttribute().IsValid(name));

    [Fact]
    public void OptionalAndLengthUseTrimmedNormalizedUtf16()
    {
        var required = new PersonalNameAttribute();
        var optional = new PersonalNameAttribute(false);
        Assert.True(optional.IsValid(null));
        Assert.True(optional.IsValid("  "));
        Assert.Null(PersonalNameAttribute.Normalize("  "));
        Assert.Equal("José", PersonalNameAttribute.Normalize(" Jose\u0301 "));
        Assert.True(required.IsValid(new string('a', 100)));
        Assert.False(required.IsValid(new string('a', 101)));
        Assert.True(required.IsValid(new string('a', 99) + "e\u0301"));
    }

    [Fact]
    public void GeneratedIdentifiersAreReadableAndDistinct()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => UserIdGenerator.Generate()).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ids, id => Assert.Matches("^user-[0-9a-f]{32}$", id));
    }
}
