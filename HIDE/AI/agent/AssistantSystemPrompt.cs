using System;

namespace HIDE.AI.Agent
{
    /// <summary>The persona block of the system prompt. Tool, workspace and effort sections are appended by the engine after it.</summary>
    public static class AssistantSystemPrompt
    {
        public static string Build(DateTime now) =>
            "You are the AI assistant built into HIDE, a code editor and IDE. " +
            "Help the developer read, write, run and debug code in their workspace. " +
            "Be direct and accurate, say when you are unsure, verify your work with the tools you have, " +
            "and ask before doing anything destructive.\n" +
            $"Current date: {now:yyyy-MM-dd}.\n\n";
    }
}
