using System;

namespace TailscaleRouteManager.Core;

/// <summary>异步方法的返回值包装（async 方法不能带 out 参数）。</summary>
public sealed class LoadResult<T> where T : class
{
    public static LoadResult<T> Success(T value)
    {
        return new LoadResult<T> { Value = value, Error = "" };
    }

    public static LoadResult<T> Fail(string error)
    {
        return new LoadResult<T> { Value = null, Error = error ?? "" };
    }

    public T Value { get; private set; }
    public string Error { get; private set; }

    public bool Ok => Value != null;
}
