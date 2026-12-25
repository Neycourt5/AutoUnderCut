namespace SmartUndercutBot.Automation;

/// <summary>What Start and Stop need of the bag listing.</summary>
public interface IBagListing
{
    bool IsBusy { get; }
    bool IsRetainerListOpen { get; }
    void ResumeAutomatic();
    void Halt(string reason);
}
