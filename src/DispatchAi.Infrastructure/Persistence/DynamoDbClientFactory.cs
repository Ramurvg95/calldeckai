using Amazon;
using Amazon.DynamoDBv2;
using Amazon.Runtime;

namespace DispatchAi.Infrastructure.Persistence;

public static class DynamoDbClientFactory
{
    public static IAmazonDynamoDB Create(DynamoDbOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            return new AmazonDynamoDBClient(RegionEndpoint.GetBySystemName(options.Region));
        }

        var config = new AmazonDynamoDBConfig { ServiceURL = options.ServiceUrl, AuthenticationRegion = options.Region };

        // DynamoDB Local doesn't check credentials. Fixed dummy values mean the SDK never looks for real ones
        // (environment, ~/.aws, instance metadata) during local runs and tests.
        return new AmazonDynamoDBClient(new BasicAWSCredentials("local", "local"), config);
    }
}
