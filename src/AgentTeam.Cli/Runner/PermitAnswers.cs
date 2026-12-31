using AgentTeam.Cli.Client;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Cli.Runner;

public sealed partial class RunnerLoop
{
    /// <summary>Human's answers to the agent's own permission questions: they never start a turn.</summary>
    sealed class PermitAnswers(RunnerLoop loop)
    {
        /// <summary>
        /// Architect (T-8 QA): human's answer (from human only) to a permit question (thread perm-&lt;agent&gt;, replyTo = a question of this
        /// agent there) has already been consumed by permit: the runner acks it and logs `permission_answer`, no turn.
        /// The other messages of the batch go on as usual. If the ack fails the answer stays out of the turn anyway.
        /// </summary>
        public async Task<List<MessageDto>> RemoveFromAsync(List<MessageDto> messages, CancellationToken ct)
        {
            var thread = $"perm-{loop.agent.Name}";
            var answers = new List<MessageDto>();
            foreach (var m in messages)
            {
                // Only human answers permit: another agent's answer there is a normal message for the agent.
                if (m.Type == MessageType.Answer && m.Thread == thread && Address.TryParse(m.From, out var from) && from.Kind == AddressKind.Human
                    && m.ReplyTo is { } replyTo && await loop.IsOurQuestionAsync(replyTo, ct))
                {
                    answers.Add(m);
                }
            }
            if (answers.Count == 0)
            {
                return messages;
            }
            var ids = answers.Select(m => m.Id).ToList();
            loop.deliveredToTurn.UnionWith(ids);
            try
            {
                await loop.api!.AckAsync(loop.projectId, ids, ct);
            }
            catch (CliException)
            {
            }
            loop.Log("permission_answer", Ids(answers));
            return [.. messages.Where(m => !ids.Contains(m.Id))];
        }
    }
}
