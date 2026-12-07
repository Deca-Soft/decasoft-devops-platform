namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// One read at a time: however many are asked for while one runs, one more runs after it. No lock: only the page's circuit
/// calls it, and the circuit runs one piece of the page's work at a time.
/// </summary>
internal sealed class CoalescedReads
{
    private bool reading;
    private bool readAgain;

    public async Task ReadAsync(Func<Task> read)
    {
        ArgumentNullException.ThrowIfNull(read);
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
}
