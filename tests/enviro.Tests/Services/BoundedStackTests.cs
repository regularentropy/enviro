using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

public class BoundedStackTests
{
    [Fact]
    public void Pushing_past_the_limit_drops_the_oldest_entries()
    {
        var stack = new BoundedStack<int>();

        for (var i = 0; i < BoundedStack<int>.Limit + 50; i++)
            stack.Push(i);

        Assert.Equal(BoundedStack<int>.Limit, stack.Count);

        // LIFO: the first pop is the newest entry; the bottom of the stack is entry 50,
        // because the oldest 50 were dropped.
        Assert.Equal(BoundedStack<int>.Limit + 49, stack.Pop());

        var bottom = 0;
        while (stack.TryPop(out var item))
            bottom = item;

        Assert.Equal(50, bottom);
        Assert.Equal(0, stack.Count);
    }
}
