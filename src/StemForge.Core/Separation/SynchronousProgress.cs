namespace StemForge.Core.Separation;

/// <summary>
/// An <see cref="IProgress{T}"/> that runs its handler on the reporting thread, in order. Unlike
/// <see cref="Progress{T}"/>, which posts to the captured synchronization context (the thread pool
/// when there is none, as in the CLI), reports can neither reorder nor overlap. The pipeline's
/// percent math keeps per-run state, so a bar that must never go backwards needs this.
/// </summary>
internal sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
