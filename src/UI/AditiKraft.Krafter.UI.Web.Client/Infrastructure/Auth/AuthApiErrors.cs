using System.Text.Json;
using Refit;

namespace AditiKraft.Krafter.UI.Web.Client.Infrastructure.Auth;

public static class AuthApiErrors
{
    private const string Fallback = "Unable to complete authentication. Please try again.";

    public static async Task<Response> CallAsync(Func<Task<Response>> call, CancellationToken cancellationToken = default)
    {
        // Reuse transport handling for management responses that intentionally have no Data field.
        Response<Response> result = await CallAsync(async () =>
        {
            Response? response = await call();
            if (response?.IsError == true && string.IsNullOrWhiteSpace(response.Message))
                response.Message = Fallback;
            return response is null
                ? Response<Response>.CustomError("Invalid server response. Please sign in again.", 502)
                : Response<Response>.Success(response);
        }, cancellationToken);
        return result.IsError ? new Response
        { IsError = true, StatusCode = result.StatusCode, Message = result.Message, Error = result.Error } : result.Data!;
    }

    public static async Task<Response<T>> CallAsync<T>(Func<Task<Response<T>>> call, CancellationToken cancellationToken = default)
    {
        try
        {
            Response<T>? response = await call();
            if (response?.IsError == true && string.IsNullOrWhiteSpace(response.Message))
                response.Message = Fallback;
            return response is null || (!response.IsError && response.Data is null)
                ? Response<T>.CustomError("Invalid server response. Please sign in again.", 502)
                : response;
        }
        catch (ApiException ex)
        {
            // Preserve useful server feedback without logging secret-bearing request/response payloads.
            int status = (int)ex.StatusCode;
            if (status is >= 200 and < 300) status = 502;
            try
            {
                if (!string.IsNullOrEmpty(ex.Content))
                {
                    Response<T>? result = JsonSerializer.Deserialize<Response<T>>(ex.Content, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (result?.IsError == true)
                    {
                        if (string.IsNullOrWhiteSpace(result.Message)) result.Message = Fallback;
                        result.StatusCode = status;
                        return result;
                    }
                }
            }
            catch (JsonException)
            {
            }
            return Response<T>.CustomError(Fallback, status);
        }
        catch (JsonException)
        {
            return Response<T>.CustomError("Invalid server response. Please sign in again.", 502);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Response<T>.CustomError("Authentication timed out. Please try again.", 503);
        }
        catch (HttpRequestException)
        {
            return Response<T>.CustomError("Unable to reach the server. Please try again.", 503);
        }
    }
}
