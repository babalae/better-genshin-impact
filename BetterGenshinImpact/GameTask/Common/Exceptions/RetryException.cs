namespace BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception; // TODO: change this namespace to BetterGenshinImpact.GameTask.Common.Exception

public class RetryException : System.Exception
{
    public RetryException() : base()
    {
    }

    public RetryException(string message) : base(message)
    {
    }

    /// <summary>标记可重试失败并保留原始异常链。</summary>
    internal RetryException(string message, System.Exception innerException) : base(message, innerException)
    {
    }
}
