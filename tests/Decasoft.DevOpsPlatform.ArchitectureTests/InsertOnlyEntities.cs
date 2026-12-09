using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The insert-only entities of docs/23 §6. The SQL integration tests compile this file too, to check the runtime role's DENY list against it.</summary>
internal static class InsertOnlyEntities
{
    public static readonly Type[] Types = [typeof(ConversationMessage), typeof(AgentToolCallStart), typeof(AgentToolCallResult), typeof(AgentModelCall),
        typeof(ReviewChain), typeof(ReviewStepStart), typeof(ReviewStepOutcomeRecord), typeof(ReviewFinding), typeof(ReviewFindingAnswer), typeof(ReviewInformationalAck)];
}
