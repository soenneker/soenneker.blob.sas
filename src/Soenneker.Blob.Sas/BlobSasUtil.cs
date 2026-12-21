using System;
using System.Threading;
using System.Threading.Tasks;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Sas;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Soenneker.Blob.Client.Abstract;
using Soenneker.Blob.Sas.Abstract;
using Soenneker.Enums.DeployEnvironment;
using Soenneker.Extensions.Configuration;
using Soenneker.Extensions.ValueTask;

namespace Soenneker.Blob.Sas;

/// <inheritdoc cref="IBlobSasUtil"/>
public sealed class BlobSasUtil : IBlobSasUtil
{
    private static readonly Action<ILogger, string, Exception?> _logGenerated =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Generated a SAS URI for blob {blob}", new LogDefineOptions { SkipEnabledCheck = true });

    private readonly IBlobClientUtil _clientUtil;
    private readonly ILogger<BlobSasUtil> _logger;

    private readonly string _environment;
    private readonly string _accountName;
    private readonly string _accountKey;

    private readonly Lazy<StorageSharedKeyCredential> _credential;
    private readonly Lazy<BlobServiceClient> _uriClient;

    public BlobSasUtil(IConfiguration config, IBlobClientUtil clientUtil, ILogger<BlobSasUtil> logger)
    {
        _clientUtil = clientUtil;
        _logger = logger;
        _environment = config.GetStringStrict("Environment");
        _accountName = config.GetStringStrict("Azure:Storage:Blob:AccountName");
        _accountKey = config.GetStringStrict("Azure:Storage:Blob:AccountKey");

        _credential = new Lazy<StorageSharedKeyCredential>(() => new StorageSharedKeyCredential(_accountName, _accountKey), true);
        _uriClient = new Lazy<BlobServiceClient>(CreateUriClient, true);
    }

    public string GetSasUri(string containerName, string relativeUrl)
    {
        BlobSasBuilder sas = GetBlobBuilder(containerName, relativeUrl);

        Uri baseUri = GetBlobAddress(containerName, relativeUrl);

        var sasUri = new UriBuilder(baseUri)
        {
            Query = sas.ToSasQueryParameters(_credential.Value)
                       .ToString()
        };

        return sasUri.ToString();
    }

    public string GetBlobUri(string container, string relativeUri) => GetBlobAddress(container, relativeUri).ToString();

    private Uri GetBlobAddress(string container, string relativeUri) =>
        _uriClient.Value.GetBlobContainerClient(container).GetBlobClient(relativeUri).Uri;

    private BlobServiceClient CreateUriClient()
    {
        Uri storageUri = _environment == DeployEnvironment.Local.Name
            ? new Uri("http://127.0.0.1:10000/devstoreaccount1/")
            : new Uri($"https://{_accountName}.blob.core.windows.net/");

        return new BlobServiceClient(storageUri);
    }

    public async ValueTask<string?> GetSasUriWithClient(string containerName, string relativeUrl, CancellationToken cancellationToken = default)
    {
        BlobClient client = await _clientUtil.Get(containerName, relativeUrl, cancellationToken: cancellationToken)
                                             .NoSync();

        if (client.CanGenerateSasUri)
        {
            BlobSasBuilder sasBuilder = GetBlobBuilder(containerName, relativeUrl);

            Uri sasUri = client.GenerateSasUri(sasBuilder);

            if (_logger.IsEnabled(LogLevel.Debug))
                _logGenerated(_logger, client.Uri.GetLeftPart(UriPartial.Path), null);

            return sasUri.ToString();
        }

        _logger.LogError("BlobClient must be authorized with Shared Key credentials to create a service SAS.");

        return null;
    }

    private BlobSasBuilder GetBlobBuilder(string containerName, string relativeUrl)
    {
        DateTimeOffset utcNow = DateTimeOffset.UtcNow;

        DateTimeOffset startsOn = utcNow.AddMinutes(-5);
        DateTimeOffset expiresOn = utcNow.AddMonths(1);

        var sas = new BlobSasBuilder
        {
            BlobContainerName = containerName,
            BlobName = relativeUrl,
            StartsOn = startsOn,
            ExpiresOn = expiresOn,
            Resource = "b" //b = blob, c = container,
        };

        if (_environment != DeployEnvironment.Local.Name)
            sas.Protocol = SasProtocol.Https;

        sas.SetPermissions(BlobSasPermissions.Read);

        return sas;
    }

    public Uri GetAccountSasUri(Uri storageUri)
    {
        DateTimeOffset utcNow = DateTimeOffset.UtcNow;

        DateTimeOffset startsOn = utcNow.AddMinutes(-5);
        DateTimeOffset expiresOn = utcNow.AddHours(1);

        var sas = new AccountSasBuilder
        {
            StartsOn = startsOn,
            ExpiresOn = expiresOn, // Access expires in 1 hour! May want to change this
            ResourceTypes = AccountSasResourceTypes.Container | AccountSasResourceTypes.Object,
            Protocol = SasProtocol.Https,
            Services = AccountSasServices.Blobs
        };

        sas.SetPermissions(AccountSasPermissions.Read | AccountSasPermissions.List);


        var sasUri = new UriBuilder(storageUri.AbsoluteUri.TrimEnd('/'))
        {
            Query = sas.ToSasQueryParameters(_credential.Value)
                       .ToString()
        };

        return sasUri.Uri;
    }
}
