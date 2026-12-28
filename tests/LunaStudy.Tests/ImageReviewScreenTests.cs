#pragma warning disable BL0006 // The render tree is read to find the buttons, with no browser and no new library.
using LunaStudy.Core;
using LunaStudy.UI;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace LunaStudy.Tests;

/// <summary>The clicks of the screen that looks through the image questions.</summary>
public sealed partial class ImageQuestionTests
{
    /// <summary>Draws a component without a browser, and clicks its buttons by their text.</summary>
    private sealed class Screen(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        private int root;

        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public static async Task<Screen> Show<T>(Dictionary<string, object?> parameters) where T : IComponent
        {
            var services = new ServiceCollection().AddSingleton<IJSRuntime, NoScript>().AddSingleton<BackButton>();
            var screen = new Screen(services.BuildServiceProvider());
            await screen.Dispatcher.InvokeAsync(() =>
            {
                screen.root = screen.AssignRootComponentId(screen.InstantiateComponent(typeof(T)));
                return screen.RenderRootComponentAsync(screen.root, ParameterView.FromDictionary(parameters));
            });
            return screen;
        }

        /// <param name="clicks">Which click of a double click it is: 1 or 2.</param>
        public Task Click(string label, int clicks = 1) => Dispatcher.InvokeAsync(() =>
        {
            var frames = GetCurrentRenderTreeFrames(root);
            var all = frames.Array.Take(frames.Count).ToList();
            for (var i = 0; i < all.Count; i++)
            {
                if (all[i] is not { FrameType: RenderTreeFrameType.Element, ElementName: "button" }) continue;
                var inside = all.GetRange(i, all[i].ElementSubtreeLength);
                var text = string.Concat(inside.Select(f => f.FrameType switch
                {
                    RenderTreeFrameType.Text => f.TextContent,
                    RenderTreeFrameType.Markup => f.MarkupContent,
                    _ => "",
                }));
                if (text.Trim() != label) continue;
                var handler = inside.Single(f => f.AttributeName == "onclick").AttributeEventHandlerId;
                return DispatchEventAsync(handler, null, new MouseEventArgs { Detail = clicks });
            }
            throw new InvalidOperationException($"No button \"{label}\".");
        });

        // There is no page, so nothing can be given the focus.
        protected override void HandleException(Exception exception)
        {
            if (!exception.Message.Contains("ElementReference")) throw new InvalidOperationException("Screen", exception);
        }

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;

        private sealed class NoScript : IJSRuntime
        {
            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;

            public ValueTask<TValue> InvokeAsync<TValue>(
                string identifier, CancellationToken cancellationToken, object?[]? args) => default;
        }
    }

    private static Task<Screen> LookThrough(QuestionJob job) =>
        Screen.Show<ImageReview>(new() { [nameof(ImageReview.Job)] = job });

    [Theory]
    [InlineData("Use it", ReviewState.Approved)]
    [InlineData("Drop it", ReviewState.Dropped)]
    public async Task The_second_click_of_a_double_click_does_not_answer_the_next_question(
        string button, ReviewState chosen)
    {
        var job = await WithImageQuestions();
        var screen = await LookThrough(job);

        await screen.Click(button);
        await screen.Click(button, clicks: 2);

        Assert.Equal([chosen, ReviewState.Waiting, ReviewState.Waiting, ReviewState.Waiting], States(job));
    }

    [Fact]
    public async Task Skip_leaves_the_question_waiting_and_choices_go_to_the_one_shown()
    {
        var job = await WithImageQuestions();
        var screen = await LookThrough(job);

        await screen.Click("Skip");
        await screen.Click("Skip", clicks: 2);
        await screen.Click("Use it");
        await screen.Click("Previous");
        await screen.Click("Drop it");

        Assert.Equal(
            [ReviewState.Waiting, ReviewState.Dropped, ReviewState.Waiting, ReviewState.Waiting], States(job));
        await screen.Click("Undo");
        Assert.Equal(ReviewState.Approved, job.StateOf(job.FromImages[1]));
    }

    /// <summary>After the last question the row of buttons has only Previous, Undo and Back, so that Undo stands
    /// where "Drop it" was.</summary>
    [Theory]
    [InlineData("Drop it", ReviewState.Dropped)]
    [InlineData("Use it", ReviewState.Approved)]
    public async Task A_double_click_on_the_last_question_does_not_take_the_choice_back(
        string button, ReviewState chosen)
    {
        var job = await WithImageQuestions();
        var screen = await LookThrough(job);
        for (var i = 0; i < 3; i++) await screen.Click("Skip");
        await screen.Click(button);

        await screen.Click("Undo", clicks: 2);

        Assert.Equal(chosen, job.StateOf(job.FromImages[3]));
    }
}
