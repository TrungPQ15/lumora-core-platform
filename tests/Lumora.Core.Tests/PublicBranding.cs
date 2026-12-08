using Lumora.Core.Application.Features.Branding;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>
/// The public image address is process-wide (set once at start-up), so tests that set it run on their own, after the
/// parallel tests, and put it back.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PublicBranding
{
    public const string Name = "Public branding address";

    public static async Task RunAsync(Func<Task> test)
    {
        try
        {
            BrandingImages.UsePublicBaseUrl(null);
            await test();
        }
        finally
        {
            BrandingImages.UsePublicBaseUrl(null);
        }
    }
}
