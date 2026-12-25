using SmartUndercutBot.Core.Models;

// Only the boundary to Dalamud is substituted. Tests compile and run the actual
// procurement controller, configuration, ledger, and IPC adapters.
namespace Dalamud.Configuration
{
    public interface IPluginConfiguration { int Version { get; set; } }
}

namespace Dalamud.Game.Chat
{
    public interface ILogMessage { uint LogMessageId { get; } }
}

namespace Dalamud.Game.Text.SeStringHandling
{
    public sealed record SeString(string TextValue);
}

namespace Dalamud.Plugin.Services
{
    using Dalamud.Game.Chat;
    using Dalamud.Game.Text.SeStringHandling;
    public interface IChatGui
    {
        delegate void OnLogMessageDelegate(ILogMessage message);
        event OnLogMessageDelegate LogMessage;
    }
    public interface IToastGui
    {
        delegate void OnErrorToastDelegate(ref SeString message, ref bool isHandled);
        event OnErrorToastDelegate ErrorToast;
    }
    public interface IFramework { event Action<IFramework>? Update; }
    public interface ICommandManager { bool ProcessCommand(string command); }
    public interface IPlayerState
    {
        bool IsLoaded { get; }
        TestWorldRef CurrentWorld { get; }
        TestWorldRef HomeWorld { get; }
    }
    public record TestWorldRef(TestWorld Value);
    public record TestWorld(string Name);
}

namespace Dalamud.Plugin.Ipc
{
    public interface ICallGateSubscriber<T>
    {
        bool HasFunction { get; }
        bool HasAction { get; }
        T InvokeFunc();
        void InvokeAction();
    }
    public interface ICallGateSubscriber<T1, T>
    {
        bool HasFunction { get; }
        T InvokeFunc(T1 arg);
    }
    public interface ICallGateSubscriber<T1, T2, T3, T>
    {
        bool HasFunction { get; }
        T InvokeFunc(T1 a, T2 b, T3 c);
    }

    public interface ICallGateSubscriber<T1, T2, T3, T4, T>
    {
        bool HasFunction { get; }
        T InvokeFunc(T1 a, T2 b, T3 c, T4 d);
    }

    public interface ICallGateSubscriber<T1, T2, T3, T4, T5, T6, T7, T>
    {
        bool HasAction { get; }
        void InvokeAction(T1 a, T2 b, T3 c, T4 d, T5 e, T6 f, T7 g);
    }
}

namespace Dalamud.Plugin
{
    using Dalamud.Plugin.Ipc;
    public interface IExposedPlugin
    {
        string InternalName { get; }
        bool IsLoaded { get; }
        bool IsDev { get; }
        Version Version { get; }
    }
    public interface IDalamudPluginInterface
    {
        IEnumerable<IExposedPlugin> InstalledPlugins { get; }
        ICallGateSubscriber<T1, T2, T3, T4, T> GetIpcSubscriber<T1, T2, T3, T4, T>(string name);
        ICallGateSubscriber<T> GetIpcSubscriber<T>(string name);
        ICallGateSubscriber<T1, T> GetIpcSubscriber<T1, T>(string name);
        ICallGateSubscriber<T1, T2, T3, T> GetIpcSubscriber<T1, T2, T3, T>(string name);
        ICallGateSubscriber<T1, T2, T3, T4, T5, T6, T7, T> GetIpcSubscriber<T1, T2, T3, T4, T5, T6, T7, T>(string name);
    }
}

namespace SmartUndercutBot.Automation
{
    public sealed class TestRetainerAutomation : IRetainerAutomation
    {
        public int? LastKnownFreeSaleSlots { get; set; } = 5;
        public int? LastKnownSaleSlotCapacity { get; set; }
        public DateTimeOffset? LastFullCheckAt { get; set; }
        public IReadOnlyList<StockExposure> ListedStock { get; set; } = [];
        // Home prices the retainer pass read while repricing, offered to shopping.
        public Dictionary<uint, (DateTimeOffset At, IReadOnlyList<MarketListing> Listings)> HomePrices { get; } = [];
        public IReadOnlyDictionary<uint, (DateTimeOffset At, IReadOnlyList<MarketListing> Listings)> ObservedHomePrices => HomePrices;
        public bool IsActive { get; set; }
        public bool RequiresManualRestart { get; set; }
        public int Starts { get; private set; }
        public void Halt(string reason) { IsActive = false; RequiresManualRestart = true; }
        public void StartNow() { Starts++; IsActive = true; RequiresManualRestart = false; }
    }

    public sealed class TestBagListing : IBagListing
    {
        public bool IsBusy { get; set; }
        public bool IsRetainerListOpen { get; set; } = true;
        public bool IsSuspended { get; private set; }
        public int Resumes { get; private set; }
        public void ResumeAutomatic() { IsSuspended = false; Resumes++; }
        public void Halt(string reason) { IsBusy = false; IsSuspended = true; }
    }
}

namespace SmartUndercutBot.Services
{
    public sealed class ConfigurationService
    {
        public Configuration Current { get; } = new();
        /// <summary>The open purchase as the file has it, which is all a crash of the game leaves.</summary>
        public PendingPurchase? SavedPurchase { get; private set; }
        public string? SaveProblem { get; set; }
        public bool Save()
        {
            Current.Normalize();
            if (SaveProblem is not null) return false;
            SavedPurchase = Current.UnconfirmedPurchase;
            UnsavedStop = false;
            return true;
        }
        public bool UnsavedStop { get; private set; }
        public void NoteUnsavedStop() => UnsavedStop = true;
    }
    public enum AutomationLogLevel { Debug, Information, Warning, Error }
    public sealed class AutomationLog
    {
        // Discovery logs from a worker while the controller logs on the test
        // thread. Match production's concurrent queue instead of losing writes.
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> messages = new();
        public IReadOnlyList<string> Messages => messages.ToArray();
        public void Add(AutomationLogLevel level, string message) => messages.Enqueue(message);
    }
    public interface IUniversalisService
    {
        string ResolveDataCenter(string configured);
        Task<IReadOnlyList<ProcurementMarketItem>> ScanAsync(IReadOnlyList<ProcurementRule> rules,
            string dataCenter, CancellationToken cancellationToken);
        Task<IReadOnlyList<MarketPriceHint>> FetchPriceHintsAsync(IReadOnlyList<ProcurementRule> rules,
            string scope, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<MarketPriceHint>>([]);
        MarketItemFacts? LookupItem(uint itemId) => null;
    }
    public interface ITaskbarAttentionService
    {
        void StopFlashing();
        void FlashUntilForeground();
    }
}
