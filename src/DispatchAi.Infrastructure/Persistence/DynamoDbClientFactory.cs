using Amazon;
using Amazon.DynamoDBv2;
using Amazon.Runtime;

namespace DispatchAi.Infrastructure.Persistence;

public static class DynamoDbClientFactory
{
    // DynamoDB Local accepts any credentials (letters and digits only). Fixed dummy values guarantee that local
    // runs never pick up, or send, real AWS keys from the machine.
    private const string LocalAccessKey = "dynamodblocal";
    private const string LocalSecretKey = "dynamodblocal";

    /// <summary>
    /// Creates a client for DynamoDB Local when <see cref="DynamoDbOptions.ServiceUrl"/> is set, otherwise for
    /// the regional AWS endpoint using the default credential chain (the Lambda execution role in AWS).
    /// Creating the client makes no network calls.
    /// </summary>
    public static IAmazonDynamoDB Create(DynamoDbOptions options)
    {
        var config = new AmazonDynamoDBConfig();

        if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;
            config.AuthenticationRegion = options.Region;
            return new AmazonDynamoDBClient(new BasicAWSCredentials(LocalAccessKey, LocalSecretKey), config);
        }

        config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        return new AmazonDynamoDBClient(config);
    }
}
