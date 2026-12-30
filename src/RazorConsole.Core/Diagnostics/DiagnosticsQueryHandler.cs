// Copyright (c) RazorConsole. All rights reserved.

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Core.Diagnostics;

/// <summary>
/// Answers the read-only methods of the diagnostics protocol as messages, whatever carries them: the endpoint's
/// connections, or the website's host, where the page calls into the app directly.
/// </summary>
internal sealed partial class DiagnosticsQueryHandler(
    DiagnosticsState state,
    DiagnosticsAppQueries queries,
    DiagnosticsSnapshotObserver? observer,
    ILogger logger)
{
    public DiagnosticsAppQueries Queries => queries;

    // A frame is published when the renderer delivers its snapshot to observers. The focus manager tracks the renderer
    // itself, in the work item of each render, so it has already seen every frame published here: its focus keys are
    // never behind the frame an answer reads.
    public async Task<DiagnosticsMessage> HandleAsync(DiagnosticsMessage message, long id)
    {
        DiagnosticsFrame? frame = null;
        if (message.Method is DiagnosticsAppMethods.Tree or DiagnosticsAppMethods.Find or DiagnosticsAppMethods.Inspect
                or DiagnosticsAppMethods.InspectAt or DiagnosticsAppMethods.Focus or DiagnosticsAppMethods.Elements
            && state.LatestFrame is null)
        {
            // An empty tree here would read as "the app renders nothing"; the client waits and asks again.
            return DiagnosticsMessage.Failure(id, NotRenderedYet().ToError());
        }

        if (message.Method is DiagnosticsAppMethods.Tree or DiagnosticsAppMethods.Find or DiagnosticsAppMethods.Inspect
            or DiagnosticsAppMethods.InspectAt or DiagnosticsAppMethods.Focus or DiagnosticsAppMethods.Elements)
        {
            frame = await GetCurrentFrameAsync().ConfigureAwait(false);
        }
        else if (message.Method == DiagnosticsAppMethods.Screen && observer is not null)
        {
            await observer.EnsureCurrentAsync().ConfigureAwait(false);
        }

        return Dispatch(message, id, frame);
    }

    public static DiagnosticsProtocolException NotRenderedYet()
        => new(
            DiagnosticsErrorCodes.AppLayerUnavailable,
            "The app has not rendered its first frame yet.",
            errorData: JsonSerializer.SerializeToElement(
                new DiagnosticsUnavailableData(DiagnosticsUnavailableReasons.NotRenderedYet),
                DiagnosticsJsonContext.Default.DiagnosticsUnavailableData));

    /// <summary>The latest frame, laid out for the terminal's current size.</summary>
    public async Task<DiagnosticsFrame?> GetCurrentFrameAsync()
    {
        // After a resize the latest frame still has the old layout and canvas.
        if (observer is not null)
        {
            await observer.EnsureCurrentAsync().ConfigureAwait(false);
        }

        return state.LatestFrame;
    }

    private DiagnosticsMessage Dispatch(DiagnosticsMessage message, long id, DiagnosticsFrame? frame)
    {
        var context = DiagnosticsJsonContext.Default;
        try
        {
            return message.Method switch
            {
                DiagnosticsAppMethods.Tree => Success(id, queries.Tree(message.GetParams(context.TreeParams) ?? new TreeParams(), frame), context.TreeResult),
                DiagnosticsAppMethods.Find => Success(id, queries.Find(Required(message, context.FindParams), frame), context.FindResult),
                DiagnosticsAppMethods.Inspect => Success(id, queries.Inspect(Required(message, context.InspectParams), frame), context.InspectResult),
                DiagnosticsAppMethods.InspectAt => Success(id, queries.InspectAt(Required(message, context.InspectAtParams)), context.InspectAtResult),
                DiagnosticsAppMethods.Focus => Success(id, queries.Focus(), context.FocusResult),
                DiagnosticsAppMethods.Route => Success(id, queries.Route(), context.RouteResult),
                DiagnosticsAppMethods.Errors => Success(id, queries.Errors(message.GetParams(context.ErrorsParams) ?? new ErrorsParams()), context.ErrorsResult),
                DiagnosticsAppMethods.Logs => Success(id, queries.Logs(message.GetParams(context.LogsParams) ?? new LogsParams()), context.LogsResult),
                DiagnosticsAppMethods.Stats => Success(id, queries.Stats(), context.StatsResult),
                DiagnosticsAppMethods.Elements => Success(id, queries.Elements(message.GetParams(context.ElementsParams) ?? new ElementsParams(), frame), context.ElementsResult),
                DiagnosticsAppMethods.Events => Success(id, queries.Events(message.GetParams(context.EventsParams) ?? new EventsParams()), context.EventsResult),
                DiagnosticsAppMethods.Screen => Success(id, queries.Screen(message.GetParams(context.ScreenParams) ?? new ScreenParams()), context.ScreenResult),
                DiagnosticsProtocol.HelloMethod => Failure(id, DiagnosticsErrorCodes.InvalidRequest, "hello was already sent."),
                _ => Failure(id, DiagnosticsErrorCodes.MethodNotFound, $"Unknown method '{message.Method}'."),
            };
        }
        catch (DiagnosticsProtocolException ex)
        {
            return DiagnosticsMessage.Failure(id, ex.ToError());
        }
        catch (RegexMatchTimeoutException)
        {
            return Failure(id, DiagnosticsErrorCodes.InvalidParams, "The selector's regular expression took too long.");
        }
        catch (Exception ex)
        {
            LogRequestFailed(logger, message.Method, ex);
            return Failure(id, DiagnosticsErrorCodes.Internal, ex.Message);
        }
    }

    private static T Required<T>(DiagnosticsMessage message, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
        => message.GetParams(typeInfo)
            ?? throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.InvalidParams, $"{message.Method} needs parameters.");

    private static DiagnosticsMessage Success<T>(long id, T result, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
        => DiagnosticsMessage.Success(id, result, typeInfo);

    private static DiagnosticsMessage Failure(long id, string code, string message)
        => DiagnosticsMessage.Failure(id, new DiagnosticsError(code, message));

    [LoggerMessage(Level = LogLevel.Warning, Message = "The diagnostics request {Method} failed.")]
    private static partial void LogRequestFailed(ILogger logger, string? method, Exception exception);
}
