namespace LunaStudy.Core;

/// <summary>
/// The one question job there is, and its run. Kept apart from the screens, so that a run and the finished pack
/// outlive them. Used from the screen's thread. Only <see cref="Progress"/>, <see cref="Running"/>,
/// <see cref="Failure"/> and <see cref="Changed"/> come from the run, and <see cref="Job"/> must not be read
/// further than its title and model while <see cref="Running"/>.
/// </summary>
public sealed class QuestionRun(QuestionJobStore store, OllamaClient ollama)
{
    private CancellationTokenSource? cancel;
    private Task task = Task.CompletedTask;
    private Pack? finished;
    /// <summary>The choices about image questions that <see cref="finished"/> was made after.</summary>
    private int finishedChoices;
    private volatile bool running;

    /// <summary>The job, or null if there is none or it is not loaded.</summary>
    public QuestionJob? Job { get; private set; }
    public bool Running => running;
    /// <summary>Whether a run has been told to stop and has not yet done so.</summary>
    public bool Stopping => running && cancel is { IsCancellationRequested: true };
    /// <summary>The latest news of the run, or null before the first.</summary>
    public JobProgress? Progress { get; private set; }
    /// <summary>Why the latest run ended early, as a message to show. Null if it did not, or was stopped.</summary>
    public string? Failure { get; private set; }
    public string? LoadWarning => store.LoadWarning;

    /// <summary>There is news of the run, or it has ended. Raised on the run's thread.</summary>
    public event Action? Changed;

    /// <summary>Loads the saved job, if there is one and it is not loaded.</summary>
    /// <returns>False if it could not be read. A new job must then not be started, as it would take its place.
    /// </returns>
    public bool TryLoad()
    {
        if (Job is not null) return true;
        try
        {
            Job = store.Load();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Saves a new job for a pack, in place of any earlier one. <see cref="Run"/> starts the work.</summary>
    /// <param name="leftOut">The names of the topics that get no questions.</param>
    /// <exception cref="InvalidDataException">An image of the pack is missing or has changed.</exception>
    /// <exception cref="IOException">The job could not be saved.</exception>
    /// <exception cref="UnauthorizedAccessException">The job could not be saved.</exception>
    public async Task StartAsync(Pack pack, string model, IReadOnlyList<string>? leftOut = null)
    {
        await StopAsync();
        Forget();
        Job = await Task.Run(() => store.Start(pack, model, leftOut));
    }

    /// <summary>Works on the job in the background, until it is finished, fails or is stopped.</summary>
    public void Run(string model)
    {
        if (running || Job is not { Finished: false } job) return;
        finished = null;
        Progress = null;
        Failure = null;
        job.Model = model;
        var client = ollama.For(model);
        var source = cancel = new CancellationTokenSource();
        running = true;
        task = Task.Run(async () =>
        {
            try
            {
                await job.RunAsync(client, Random.Shared, new Report(this), source.Token);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (QuestionJobException e)
            {
                Failure = e.Message;
            }
            // .NET's own messages are only text keys in a trimmed app.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Failure = "The questions could not be saved, so the work stopped. Check that there is room on this device.";
            }
            // Nothing else is expected, but a run must never end without a word.
            catch (Exception)
            {
                Failure = "Making the questions stopped because of an error. What was saved before it is kept.";
            }
            finally
            {
                running = false;
                Changed?.Invoke();
            }
        });
    }

    /// <summary>Runs a finished job again for the images that were not used. Ends at once if there still is no
    /// model that can see them.</summary>
    /// <exception cref="IOException">The job could not be saved.</exception>
    /// <exception cref="UnauthorizedAccessException">The job could not be saved.</exception>
    public void RunImages(string model)
    {
        if (running || Job is null) return;
        Job.AddImagePass();
        Run(model);
    }

    /// <summary>Tells the run to stop. What is ready is kept.</summary>
    public void Stop()
    {
        if (running) cancel?.Cancel();
    }

    /// <summary>Stops the run and waits until it has saved and ended.</summary>
    public Task StopAsync()
    {
        Stop();
        return task;
    }

    /// <summary>The pack with the new questions in batteries. The division is random, so it is made once and kept
    /// until the job is worked on again, an image question is approved or dropped, or the job is thrown away. Not to
    /// be called while it runs.</summary>
    public Pack Finish()
    {
        if (finished is null || finishedChoices != Job!.Choices)
        {
            finishedChoices = Job!.Choices;
            finished = Job.Finish(Random.Shared);
        }
        return finished;
    }

    /// <summary>Stops any run and throws the job away.</summary>
    /// <exception cref="IOException">It could not be removed.</exception>
    /// <exception cref="UnauthorizedAccessException">It could not be removed.</exception>
    public async Task DeleteAsync()
    {
        await StopAsync();
        try
        {
            store.Delete();
            Forget();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Part of it may be gone, so what is left on disk is asked.
            Forget();
            TryLoad();
            throw;
        }
    }

    private void Forget()
    {
        Job = null;
        finished = null;
        Progress = null;
        Failure = null;
    }

    private sealed class Report(QuestionRun run) : IProgress<JobProgress>
    {
        void IProgress<JobProgress>.Report(JobProgress value)
        {
            run.Progress = value;
            run.Changed?.Invoke();
        }
    }
}
