using System.Globalization;
using System.Text.Json;
using Amazon.DynamoDBv2.Model;
using DispatchAi.Application.Intake;
using DispatchAi.Domain.Intake;
using DispatchAi.Domain.Workflows;
using DispatchAi.Infrastructure.Persistence;

namespace DispatchAi.Infrastructure.Intake;

/// <summary>
/// <c>T#{tenant}</c> / <c>INTAKE#{conversationId}</c>: the session as JSON plus a numeric <c>Version</c>. Every save is
/// conditional on the version it read (AP12), so two concurrent updates cannot silently overwrite each other.
/// </summary>
public sealed class DynamoIntakeSessionStore(TenantScopedTable table, TenantKeys keys, TimeProvider time) : IIntakeSessionStore
{
    public const string SortKeyPrefix = "INTAKE#";

    private const string DataAttribute = "Data";
    private const string VersionAttribute = "Version";

    public async Task<StoredIntakeSession?> GetAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var response = await table.GetItemAsync(new GetItemRequest { Key = Key(conversationId), ConsistentRead = true }, cancellationToken);
        if (!response.IsItemSet)
        {
            return null;
        }

        var dto = JsonSerializer.Deserialize<IntakeStateDto>(response.Item[DataAttribute].S, Json)!;
        return new StoredIntakeSession(dto.ToState(), long.Parse(response.Item[VersionAttribute].N, CultureInfo.InvariantCulture));
    }

    public async Task<bool> TrySaveAsync(string conversationId, IntakeState state, long expectedVersion, CancellationToken cancellationToken = default)
    {
        var item = Key(conversationId);
        item[DataAttribute] = new() { S = JsonSerializer.Serialize(IntakeStateDto.From(state), Json) };
        item[VersionAttribute] = new() { N = (expectedVersion + 1).ToString(CultureInfo.InvariantCulture) };
        item["UpdatedAtUtc"] = new() { S = time.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture) };

        var request = new PutItemRequest { Item = item };
        if (expectedVersion == 0)
        {
            request.ConditionExpression = "attribute_not_exists(PK)";
        }
        else
        {
            request.ConditionExpression = "#version = :expected";
            request.ExpressionAttributeNames = new() { ["#version"] = VersionAttribute };
            request.ExpressionAttributeValues = new() { [":expected"] = new() { N = expectedVersion.ToString(CultureInfo.InvariantCulture) } };
        }

        try
        {
            await table.PutItemAsync(request, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    private Dictionary<string, AttributeValue> Key(string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || conversationId.Contains('#') || conversationId.Length > 128)
        {
            throw new ArgumentException("A conversation id must be non-empty, at most 128 characters and must not contain '#'.", nameof(conversationId));
        }

        return new Dictionary<string, AttributeValue>
        {
            [DispatchTable.PartitionKey] = new() { S = keys.Tenant },
            [DispatchTable.SortKey] = new() { S = SortKeyPrefix + conversationId },
        };
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // The stored shape. Answer values are polymorphic in the domain, so they are written as explicit fields.
    private sealed record IntakeStateDto(
        Dictionary<string, AnswerDto> Answers,
        List<string> PendingClarifications,
        string? Trade,
        int? DefinitionVersion,
        string? CategoryId,
        string? EscalatedRuleId)
    {
        public static IntakeStateDto From(IntakeState state) => new(
            state.Answers.ToDictionary(a => a.Key, a => AnswerDto.From(a.Value)),
            [.. state.PendingClarifications],
            state.Trade,
            state.DefinitionVersion,
            state.CategoryId,
            state.EscalatedRuleId);

        public IntakeState ToState() => new(
            Answers.ToDictionary(a => a.Key, a => a.Value.ToAnswer(), StringComparer.Ordinal),
            new HashSet<string>(PendingClarifications, StringComparer.Ordinal),
            Trade,
            DefinitionVersion,
            CategoryId,
            EscalatedRuleId);
    }

    private sealed record AnswerDto(bool? Boolean, string? Text, bool Uncertain)
    {
        public static AnswerDto From(Answer answer) => answer.Value switch
        {
            BooleanValue b => new(b.Value, null, answer.IsUncertain),
            TextValue t => new(null, t.Value, answer.IsUncertain),
            _ => new(null, null, answer.IsUncertain),
        };

        public Answer ToAnswer()
        {
            AnswerValue? value = Boolean is { } b ? AnswerValue.Of(b) : Text is { } t ? AnswerValue.Of(t) : null;
            return Uncertain ? Answer.Uncertain(value) : Answer.Certain(value ?? throw new InvalidDataException("A certain answer has no value."));
        }
    }
}
