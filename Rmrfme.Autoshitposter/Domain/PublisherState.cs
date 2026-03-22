namespace Autoshitposter.Domain;

/// <summary>
/// Singleton. Holds runtime publishing toggle (resets to running on restart).
/// </summary>
public class PublisherState
{
    public bool IsPaused { get; private set; }

    public void Pause()  => IsPaused = true;
    public void Resume() => IsPaused = false;
}
