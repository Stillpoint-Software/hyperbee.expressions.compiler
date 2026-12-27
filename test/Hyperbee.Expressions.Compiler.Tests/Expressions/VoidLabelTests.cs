using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// A jump or a label can have a value though its target is void. The value is run and thrown away.
/// </summary>
[TestClass]
public class VoidLabelTests
{
    private readonly List<string> _calls = [];

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Interpret )]
    [DataRow( CompilerType.Hyperbee )]
    public void JumpToAVoidLabel_ShouldRunItsValue( CompilerType compilerType )
    {
        var label = Label();

        Run( compilerType, Goto( label, Log( "value" ) ), Log( "skipped" ), Label( label ) );

        Assert.AreEqual( "value", string.Join( ",", _calls ) );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Interpret )]
    [DataRow( CompilerType.Hyperbee )]
    public void JumpToAVoidLabel_ShouldRunItsVoidValue( CompilerType compilerType )
    {
        var label = Label();

        Run( compilerType, Goto( label, LogOnly( "value" ) ), Log( "skipped" ), Label( label ) );

        Assert.AreEqual( "value", string.Join( ",", _calls ) );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Interpret )]
    [DataRow( CompilerType.Hyperbee )]
    public void VoidLabel_ShouldRunItsDefault_WhenReachedWithoutAJump( CompilerType compilerType )
    {
        Run( compilerType, Label( Label(), Log( "value" ) ), Label( Label(), LogOnly( "void" ) ) );

        Assert.AreEqual( "value,void", string.Join( ",", _calls ) );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Interpret )]
    [DataRow( CompilerType.Hyperbee )]
    public void VoidLabel_ShouldSkipItsDefault_WhenJumpedTo( CompilerType compilerType )
    {
        var label = Label();

        Run( compilerType, Goto( label ), Label( label, Log( "default" ) ), Log( "after" ) );

        Assert.AreEqual( "after", string.Join( ",", _calls ) );
    }

    private void Run( CompilerType compilerType, params Expression[] body ) =>
        Lambda<Action>( Block( typeof( void ), body ) ).Compile( compilerType )();

    private Expression Log( string call ) =>
        Call( Constant( this ), typeof( VoidLabelTests ).GetMethod( nameof( Add ) )!, Constant( call ) );

    private Expression LogOnly( string call ) => Block( typeof( void ), Log( call ) );

    public int Add( string call )
    {
        _calls.Add( call );
        return _calls.Count;
    }
}
