using Xunit;

// Store implementations currently share process-wide static state; individual tests
// exercise concurrency explicitly, while unrelated fixtures must not replace each other's configuration.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
