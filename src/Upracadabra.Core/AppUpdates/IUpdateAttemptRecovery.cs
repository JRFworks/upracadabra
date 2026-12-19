namespace Upracadabra.Core.AppUpdates;
// Recovery observes operation-specific evidence; it never grants update consent or invokes an installer.
public interface IUpdateAttemptRecovery
{Task<bool> TryRecoverAsync(UpdateJournalReadResult read,CancellationToken cancellationToken);}
