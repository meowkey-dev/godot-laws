namespace GodotLaws.Core.Tests.Domains;

public sealed class EnumDisplayTests
{
    private enum Action { EnemyAttack, PlayerAttack }

    [Fact]
    public void DisplayNamesActionsWhileCanonicalEncodingKeepsNumericIdentity()
    {
        Assert.EndsWith(":PlayerAttack (1)", DomainValueCodec.Format(Action.PlayerAttack));
        Assert.EndsWith(":1", DomainValueCodec.Encode(Action.PlayerAttack));
    }
}
