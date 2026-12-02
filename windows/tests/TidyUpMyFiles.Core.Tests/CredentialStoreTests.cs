using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

public sealed class CredentialStoreTests
{
    [Fact]
    public void CredentialStore_RoundTrip()
    {
        var prefix = $"TidyUpMyFiles AI test/{Guid.NewGuid()}";
        try
        {
            Assert.Null(CredentialStore.Read(AIProviderKind.Anthropic, prefix));

            Assert.True(CredentialStore.Save(AIProviderKind.Anthropic, "sk-test-ünï-123", prefix));
            Assert.Equal("sk-test-ünï-123", CredentialStore.Read(AIProviderKind.Anthropic, prefix));
            Assert.Null(CredentialStore.Read(AIProviderKind.Gemini, prefix));

            Assert.True(CredentialStore.Save(AIProviderKind.Anthropic, "replaced", prefix));
            Assert.Equal("replaced", CredentialStore.Read(AIProviderKind.Anthropic, prefix));

            CredentialStore.Delete(AIProviderKind.Anthropic, prefix);
            Assert.Null(CredentialStore.Read(AIProviderKind.Anthropic, prefix));
        }
        finally
        {
            CredentialStore.Delete(AIProviderKind.Anthropic, prefix);
        }
    }

    [Fact]
    public void Save_WithAnEmptyKey_RemovesTheEntry()
    {
        var prefix = $"TidyUpMyFiles AI test/{Guid.NewGuid()}";
        try
        {
            Assert.True(CredentialStore.Save(AIProviderKind.OpenAI, "abc", prefix));
            Assert.True(CredentialStore.Save(AIProviderKind.OpenAI, "", prefix));
            Assert.Null(CredentialStore.Read(AIProviderKind.OpenAI, prefix));
        }
        finally
        {
            CredentialStore.Delete(AIProviderKind.OpenAI, prefix);
        }
    }

    [Fact]
    public void Save_WhenTheKeyIsTooLong_KeepsTheWorkingKey()
    {
        var prefix = $"TidyUpMyFiles AI test/{Guid.NewGuid()}";
        try
        {
            Assert.True(CredentialStore.Save(AIProviderKind.Gemini, "working", prefix));

            Assert.False(CredentialStore.Save(AIProviderKind.Gemini, new string('k', CredentialStore.MaxKeyLength + 1), prefix));

            Assert.Equal("working", CredentialStore.Read(AIProviderKind.Gemini, prefix));
        }
        finally
        {
            CredentialStore.Delete(AIProviderKind.Gemini, prefix);
        }
    }
}
