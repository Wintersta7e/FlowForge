using System.Reflection;
using Avalonia.Headless.XUnit;
using FluentAssertions;

namespace FlowForge.Tests.Visual;

public sealed class VisualCollectionTests
{
    // The first test that needs the app starts it for the whole process. Started beside the parallel tests, it makes
    // those that build a view model without it fail on the wrong thread, or not, depending on who came first.
    [Fact]
    public void Every_test_that_needs_the_app_waits_for_the_parallel_ones()
    {
        IEnumerable<string> outside = typeof(VisualCollectionTests).Assembly.GetTypes()
            .Where(type => type.GetMethods().Any(method => method.GetCustomAttributes().Any(attribute => attribute is AvaloniaFactAttribute or AvaloniaTheoryAttribute)))
            .Where(type => !type.GetCustomAttributesData().Any(data =>
                data.AttributeType == typeof(CollectionAttribute) && data.ConstructorArguments[0].Value is VisualCollection.Name))
            .Select(type => type.Name);

        outside.Should().BeEmpty();
    }
}
