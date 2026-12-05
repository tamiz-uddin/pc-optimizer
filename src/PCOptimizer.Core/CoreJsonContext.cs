using System.Text.Json.Serialization;
using PCOptimizer.Core.AI;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Health;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Processes;
using PCOptimizer.Core.Settings;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.Core;

/// <summary>Source-generated JSON for everything Core serialises (AOT-safe, no reflection).</summary>
[JsonSourceGenerationOptions(WriteIndented = false, UseStringEnumConverter = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(BrokerRequest))]
[JsonSerializable(typeof(BrokerResponse))]
[JsonSerializable(typeof(List<JournalEntry>))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<TaskInfo>))]
[JsonSerializable(typeof(MachineHealth))]
[JsonSerializable(typeof(UserSecurity))]
[JsonSerializable(typeof(List<HistoryPoint>))]
[JsonSerializable(typeof(OllamaGenerateRequest))]
[JsonSerializable(typeof(OllamaGenerateResponse))]
[JsonSerializable(typeof(GeminiRequest))]
[JsonSerializable(typeof(GeminiResponse))]
[JsonSerializable(typeof(OllamaJsonRequest))]
[JsonSerializable(typeof(GeminiJsonRequest))]
[JsonSerializable(typeof(OpenAiChatRequest))]
[JsonSerializable(typeof(OpenAiChatResponse))]
[JsonSerializable(typeof(AgentTurnResponse))]
[JsonSerializable(typeof(List<SavedAgentSession>))]
internal sealed partial class CoreJsonContext : JsonSerializerContext;
