using DnsClient;
using Lumora.Core.Application.Features.EmailSettings;

namespace Lumora.Core.Infrastructure.Features.EmailSettings.Services;

/// <summary>Looks up TXT records through the server's DNS resolver, without a cache, so a fresh check sees new records.</summary>
public sealed class DnsTxtLookup : IDnsTxtLookup
{
    private static readonly LookupClient Client = new(new LookupClientOptions
    {
        UseCache = false,
        Timeout = TimeSpan.FromSeconds(4),
        Retries = 1,
        ThrowDnsErrors = false
    });

    public async Task<DnsTxtResult> LookupAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var response = await Client.QueryAsync(name, QueryType.TXT, QueryClass.IN, cancellationToken);
            // A name that does not exist simply has no records yet.
            if (response.HasError && response.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain)
                return new(false, [], response.ErrorMessage);
            var records = response.Answers.TxtRecords().Select(record => string.Concat(record.Text)).ToArray();
            return new(true, records);
        }
        catch (DnsResponseException error)
        {
            return new(false, [], error.Message);
        }
    }
}
