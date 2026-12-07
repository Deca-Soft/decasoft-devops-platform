namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// One read at a time: however many are asked for while one runs, one more runs after it. No lock: only the page's circuit
/// calls it, and the circuit runs one piece of the page's work at a time.
/// </summary>
internal sealed class CoalescedReads(Func<Task> read)
{
    private bool reading;
    private bool readAgain;

    /// <summary>Returns when the reads are done, or at once when a running read will be followed by one more.</summary>
    public async Task ReadAsync()
    {
        if (reading)
        {
            readAgain = true;
            return;
        }

        reading = true;
        try
        {
            do
            {
                readAgain = false;
                await read();
            }
            while (readAgain);
        }
        finally
        {
            reading = false;
        }
    }

    /// <summary>Returns once the read is asked for, without waiting for it: a command that asks must not last as long as the reads.</summary>
    public void Queue() => _ = ReadAsync();
}
