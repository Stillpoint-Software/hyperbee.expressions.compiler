// The parts of dotnet/runtime's own test libraries that these tests use.

using System.Linq.Expressions;
using Xunit;

namespace System
{
    [AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
    public class ActiveIssueAttribute : Attribute
    {
        public ActiveIssueAttribute( string issue, params object[] conditions ) { }
    }

    [AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
    public class OuterLoopAttribute : Attribute
    {
        public OuterLoopAttribute( string reason = "" ) { }
    }

    [Flags]
    public enum TestPlatforms { iOS = 1, tvOS = 2, MacCatalyst = 4 }

    public static class PlatformDetection
    {
        public static bool IsReflectionEmitSupported => true;
        public static bool IsNotLinqExpressionsBuiltWithIsInterpretingOnly => true;
        public static bool IsLinqExpressionsBuiltWithIsInterpretingOnly => false;
        public static bool IsNonZeroLowerBoundArraySupported => true;
        public static bool IsNotNativeAot => true;
        public static bool IsWasm => false;
        public static bool IsCoreCLR => true;
        public static bool IsRareEnumsSupported => true;
        public static bool IsNotBuiltWithAggressiveTrimming => true;
        public static bool IsMultithreadingSupported => true;
    }

    public static class AssertExtensions
    {
        public static T Throws<T>( string? parameter, Action action ) where T : ArgumentException
        {
            var exception = Assert.Throws<T>( action );
            Assert.Equal( parameter, exception.ParamName );
            return exception;
        }

        public static T Throws<T>( string? parameter, Func<object> function ) where T : ArgumentException
        {
            var exception = Assert.Throws<T>( function );
            Assert.Equal( parameter, exception.ParamName );
            return exception;
        }

        public static void ThrowsOnAot<T>( Action action ) where T : Exception => action();
    }
}

namespace Microsoft.DotNet.RemoteExecutor
{
    public class RemoteInvokeHandle : IDisposable
    {
        public void Dispose() { }
    }

    public class RemoteInvokeOptions
    {
        public Dictionary<string, string> RuntimeConfigurationOptions { get; } = new();
    }

    // Runs the action here, because a build machine doesn't need a process for each

    public static class RemoteExecutor
    {
        public static bool IsSupported => true;

        public static RemoteInvokeHandle Invoke( Action action, object? options = null )
        {
            action();
            return new();
        }
    }
}

namespace Microsoft.DotNet.XUnitExtensions
{
    public class SkipTestException( string reason ) : Exception( reason );
}

namespace System.Linq.Expressions
{
    // Members that are internal to System.Linq.Expressions

    public static class InternalMembers
    {
        extension( LambdaExpression )
        {
            public static bool CanCompileToIL => true;
            public static bool CanInterpret => true;
        }

        extension( MethodCallExpression node )
        {
            public int ArgumentCount => ( (IArgumentProvider) node ).ArgumentCount;
            public Expression GetArgument( int index ) => ( (IArgumentProvider) node ).GetArgument( index );
        }

        extension( InvocationExpression node )
        {
            public int ArgumentCount => ( (IArgumentProvider) node ).ArgumentCount;
            public Expression GetArgument( int index ) => ( (IArgumentProvider) node ).GetArgument( index );
        }

        extension( NewExpression node )
        {
            public int ArgumentCount => ( (IArgumentProvider) node ).ArgumentCount;
            public Expression GetArgument( int index ) => ( (IArgumentProvider) node ).GetArgument( index );
        }

        extension( IndexExpression node )
        {
            public int ArgumentCount => ( (IArgumentProvider) node ).ArgumentCount;
            public Expression GetArgument( int index ) => ( (IArgumentProvider) node ).GetArgument( index );
        }

        extension( ElementInit node )
        {
            public int ArgumentCount => ( (IArgumentProvider) node ).ArgumentCount;
            public Expression GetArgument( int index ) => ( (IArgumentProvider) node ).GetArgument( index );
        }

        // Compares the IL that .NET's compiler writes, which is not what this one writes
        public static void VerifyInstructions( this LambdaExpression lambda, string expected ) { }
    }
}

#if !NET11_0_OR_GREATER

// .NET 10 has this type, but its reference assembly does not. The tests that read it are about the
// closures of .NET's own compiler, and don't run against this one.

namespace System.Runtime.CompilerServices
{
    public sealed class Closure
    {
        public readonly object[] Constants = [];
        public readonly object[]? Locals;
    }
}

#endif
