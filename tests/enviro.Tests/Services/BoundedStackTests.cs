using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

public class BoundedStackTests
{
    [Fact]
    public void Push_and_Pop_are_LIFO_and_TryPop_reports_an_empty_stack()
    {
        var stack = new BoundedStack<string>();

        Assert.False(stack.TryPop(out _));
        Assert.Equal(0, stack.Count);

        stack.Push("a");
        stack.Push("b");

        Assert.Equal(2, stack.Count);
        Assert.True(stack.TryPop(out var top));
        Assert.Equal("b", top);
        Assert.Equal("a", stack.Pop());
        Assert.Equal(0, stack.Count);
        Assert.False(stack.TryPop(out _));
    }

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

    [Fact]
    public void Clear_drops_every_entry()
    {
        var stack = new BoundedStack<int>();
        stack.Push(1);
        stack.Push(2);

        stack.Clear();

        Assert.Equal(0, stack.Count);
        Assert.False(stack.TryPop(out _));
    }
}
