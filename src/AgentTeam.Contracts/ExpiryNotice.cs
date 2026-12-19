namespace AgentTeam.Contracts;

/// <summary>
/// The message a runner's `team permit` sends when nobody answered a permission question (feature 005): a `status` from the
/// asker to `human`, in the question's thread, replying to the question. The server reads it as "the question is closed"
/// (007 open questions), so the text is defined once, here.
/// </summary>
public static class ExpiryNotice
{
    public const string Prefix = "permission question ";
    public const string Suffix = " expired: denied";

    public static string Body(string questionId) => Prefix + questionId + Suffix;
}
