using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.CSharp.RuntimeBinder;
using Binder = Microsoft.CSharp.RuntimeBinder.Binder;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

// The results of a dynamic operation are compared with the System compiler in SystemParityTests

[TestClass]
public class DynamicExpressionTests
{
    private static Expression<Func<object, object>> CreateToString()
    {
        // ((dynamic) value).ToString()

        var binder = Binder.InvokeMember(
            CSharpBinderFlags.None,
            nameof( ToString ),
            null,
            typeof( DynamicExpressionTests ),
            [CSharpArgumentInfo.Create( CSharpArgumentInfoFlags.None, null )] );

        var value = Expression.Parameter( typeof( object ), "value" );
        return Expression.Lambda<Func<object, object>>( Expression.Dynamic( binder, typeof( object ), value ), value );
    }

    [TestMethod]
    public void Dynamic_ShouldBind_ForEachTypeOfArgument()
    {
        // One call site serves every call, and learns each type

        var compiled = HyperbeeCompiler.Compile( CreateToString() );

        for ( var i = 0; i < 3; i++ )
        {
            Assert.AreEqual( "hello", compiled( "hello" ) );
            Assert.AreEqual( "5", compiled( 5 ) );
            Assert.AreEqual( "True", compiled( true ) );
        }

        Assert.ThrowsExactly<RuntimeBinderException>( () => compiled( null! ) );
    }

    [TestMethod]
    public void Dynamic_ShouldCompile_WithTryCompile()
        => Assert.AreEqual( "hello", HyperbeeCompiler.TryCompile( CreateToString() )!( "hello" ) );

    [TestMethod]
    public void Dynamic_ShouldThrow_WhenWrittenToAMethod()
    {
        // The call site is an object in memory, which a method on its own can't hold

        var type = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "Dynamic" ), AssemblyBuilderAccess.Run )
            .DefineDynamicModule( "Dynamic" ).DefineType( "Program", TypeAttributes.Public );

        var method = type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, typeof( object ), [typeof( object )] );

        var ex = Assert.ThrowsExactly<NotSupportedException>( () => HyperbeeCompiler.CompileToMethod( CreateToString(), method ) );
        Assert.Contains( "dynamic expression", ex.Message );
    }
}
