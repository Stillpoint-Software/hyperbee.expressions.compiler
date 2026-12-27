global using FactAttribute = Hyperbee.Expressions.Compiler.Tests.Microsoft.FactAttribute;
global using TheoryAttribute = Hyperbee.Expressions.Compiler.Tests.Microsoft.TheoryAttribute;
global using ConditionalFactAttribute = Hyperbee.Expressions.Compiler.Tests.Microsoft.ConditionalFactAttribute;
global using ConditionalTheoryAttribute = Hyperbee.Expressions.Compiler.Tests.Microsoft.ConditionalTheoryAttribute;

using System.Runtime.CompilerServices;
using Xunit;
using Xunit.Sdk;

namespace Hyperbee.Expressions.Compiler.Tests.Microsoft;

// These take the place of xunit's own attributes, by the aliases above. They skip what AcceptedDifferences
// lists, so that Microsoft's files don't have to say it.

[XunitTestCaseDiscoverer( "Xunit.Sdk.FactDiscoverer", "xunit.execution.{Platform}" )]
public class FactAttribute : Xunit.FactAttribute
{
    public FactAttribute( [CallerFilePath] string file = "", [CallerMemberName] string method = "" ) =>
        Skip = AcceptedDifferences.Find( file, method )!;
}

[XunitTestCaseDiscoverer( "Xunit.Sdk.TheoryDiscoverer", "xunit.execution.{Platform}" )]
public class TheoryAttribute : Xunit.TheoryAttribute
{
    public TheoryAttribute( [CallerFilePath] string file = "", [CallerMemberName] string method = "" ) =>
        Skip = AcceptedDifferences.Find( file, method )!;
}

// The conditions are about platforms where trees can't be compiled, so here they always hold

public class ConditionalFactAttribute : FactAttribute
{
    public ConditionalFactAttribute( Type? type = null, string condition = "", [CallerFilePath] string file = "", [CallerMemberName] string method = "" )
        : base( file, method )
    {
    }

    public ConditionalFactAttribute( Type type, string first, string second, [CallerFilePath] string file = "", [CallerMemberName] string method = "" )
        : base( file, method )
    {
    }
}

public class ConditionalTheoryAttribute : TheoryAttribute
{
    public ConditionalTheoryAttribute( Type? type = null, string condition = "", [CallerFilePath] string file = "", [CallerMemberName] string method = "" )
        : base( file, method )
    {
    }

    public ConditionalTheoryAttribute( Type type, string first, string second, [CallerFilePath] string file = "", [CallerMemberName] string method = "" )
        : base( file, method )
    {
    }
}
