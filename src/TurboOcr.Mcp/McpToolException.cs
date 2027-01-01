namespace TurboOcr.Mcp;

public sealed class McpToolException : Exception
{
    public string Code { get; }
    public McpToolException(string code, string message) : base(message) => Code = code;
}
