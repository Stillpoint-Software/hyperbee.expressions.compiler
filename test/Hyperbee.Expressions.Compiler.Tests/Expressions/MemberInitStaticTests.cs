using System.Linq.Expressions;
using System.Reflection;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// An initializer that sets a static member. .NET sets a static field, and makes an invalid program
/// for the others, so only this compiler runs them.
/// </summary>
[TestClass]
[DoNotParallelize]
public class MemberInitStaticTests
{
    public struct Size
    {
        public int Width;
    }

    public class Holder
    {
        public static int Field;
        public static int Property { get; set; }
        public static readonly List<int> List = [];
        public static List<int> ListProperty => List;
        public static Size Size;
        public int Own { get; set; }
    }

    private static MemberInfo Member( string name ) => typeof( Holder ).GetMember( name )[0];

    [TestMethod]
    public void Initializer_ShouldSetStaticMembers()
    {
        (Holder.Field, Holder.Property, Holder.Size.Width) = (0, 0, 0);
        Holder.List.Clear();

        var add = typeof( List<int> ).GetMethod( "Add" )!;

        var made = Lambda<Func<Holder>>( MemberInit(
            New( typeof( Holder ) ),
            Bind( Member( nameof( Holder.Field ) ), Constant( 1 ) ),
            Bind( Member( nameof( Holder.Property ) ), Constant( 2 ) ),
            ListBind( Member( nameof( Holder.List ) ), ElementInit( add, Constant( 3 ) ) ),
            ListBind( Member( nameof( Holder.ListProperty ) ), ElementInit( add, Constant( 4 ) ) ),
            MemberBind( Member( nameof( Holder.Size ) ), Bind( typeof( Size ).GetField( nameof( Size.Width ) )!, Constant( 5 ) ) ),
            Bind( Member( nameof( Holder.Own ) ), Constant( 6 ) ) ) ).Compile( CompilerType.Hyperbee )();

        Assert.AreEqual( 1, Holder.Field );
        Assert.AreEqual( 2, Holder.Property );
        CollectionAssert.AreEqual( new[] { 3, 4 }, Holder.List );
        Assert.AreEqual( 5, Holder.Size.Width );
        Assert.AreEqual( 6, made.Own );
    }
}
