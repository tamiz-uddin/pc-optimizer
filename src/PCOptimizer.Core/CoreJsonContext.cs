using System.Text.Json.Serialization;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Health;
using PCOptimizer.Core.Journal;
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
internal sealed partial class CoreJsonContext : JsonSerializerContext;
