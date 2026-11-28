namespace Trex.Core.Orchestration;

/// <summary>The one-line prompt instruction for a reasoning depth the provider has no native setting for.</summary>
public static class ReasoningDepth
{
    public static string Instruction(string level) => level switch
    {
        "low" => "Reasoning depth: low. Answer quickly and briefly; do not over-analyse.",
        "medium" => "Reasoning depth: medium. Balance speed and care.",
        "high" => "Reasoning depth: high. Think carefully and check your work before answering.",
        "max" => "Reasoning depth: maximum. Reason step by step, verify each claim and weigh alternatives and failure cases before answering.",
        _ => "",
    };
}
