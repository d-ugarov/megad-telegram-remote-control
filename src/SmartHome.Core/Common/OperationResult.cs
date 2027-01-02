namespace SmartHome.Core.Common;

/// <summary> Outcome of an operation that does not throw: success, or an error message. </summary>
public class OperationResult
{
    protected OperationResult(bool isSuccess, string? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }
    public string? Error { get; }

    public static OperationResult Ok() => new(true, null);

    public static OperationResult Failed(string error) => new(false, error);

    public string Report() => IsSuccess ? "OK" : $"Failed ({Error})";

    public override string ToString() => Report();
}

public sealed class OperationResult<T> : OperationResult
{
    private OperationResult(bool isSuccess, T? data, string? error) : base(isSuccess, error)
    {
        Data = data;
    }

    /// <summary> Set when <see cref="OperationResult.IsSuccess"/>. </summary>
    public T? Data { get; }

    public static OperationResult<T> Ok(T data) => new(true, data, null);

    public new static OperationResult<T> Failed(string error) => new(false, default, error);
}
