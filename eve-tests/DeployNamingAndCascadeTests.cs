using eve.Deploy;

namespace eve.Tests;

// Every name the engine composes must be one Azure accepts for its resource type.
public sealed class DeployNamingAndCascadeTests
{
    // Every name the engine composes is checked against its type's rule, so an illegal prefix fails in the suite and not minutes into a deploy.
    // The storage account is not here, because a person creates it and declares the name.
    public static TheoryData<AzureResourceKind, string> EveryComposedName()
    {
        var context = DeployContexts.Create();

        return new TheoryData<AzureResourceKind, string>
        {
            { AzureResourceKind.ResourceGroup, context.PermanentResourceGroupName },

            // The factory, whose name is globally unique and takes single hyphens only between letters and digits.
            { AzureResourceKind.DataFactory, context.DataFactoryName }
        };
    }

    // A name Azure would refuse fails here rather than halfway through Deploy All.
    [Theory]
    [MemberData(nameof(EveryComposedName))]
    public void EveryNameIsLegalForItsResourceType(AzureResourceKind kind, string name)
    {
        Assert.True(
            AzureResourceNaming.IsLegal(kind, name, out string? problem),
            $"{kind} name '{name}' would be rejected by Azure: {problem}");
    }

    // Every permanent name comes from the one prefix, so changing it changes them all.
    [Fact]
    public void ChangingThePrefixChangesBothPermanentNames()
    {
        var renamed = DeployContexts.Create() with { PermanentPrefix = "atlas" };

        Assert.Equal("atlas", renamed.PermanentResourceGroupName);
        Assert.Equal("atlasfunctionapp", renamed.CallHandlerName);
    }

    // A name too short for its type is a configuration error; asserted against Compose directly, since the appended suffix makes even a one-character prefix legal.
    [Fact]
    public void ANameTooShortForItsTypeIsRejectedHereRatherThanByAzure()
    {
        var tooShort = Assert.Throws<InvalidOperationException>(
            () => AzureResourceNaming.Compose(AzureResourceKind.DataFactory, "ab"));

        Assert.Contains("Microsoft.DataFactory/factories", tooShort.Message);
        Assert.Contains("appsettings.json", tooShort.Message);

        // A one-character permanent prefix is still fine, because the group allows one character
        // and the factory name carries its own suffix.
        var shortPrefix = DeployContexts.Create() with { PermanentPrefix = "e" };

        Assert.Equal("e", shortPrefix.PermanentResourceGroupName);
        Assert.Equal("edatafactory", shortPrefix.DataFactoryName);
    }
}
