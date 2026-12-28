namespace Apache.Calcite.Cosmos.Adapter.Tests.Coverage
{

    /// <summary>
    /// A member of the adapter as the decider inventory names it: its type, by namespace past <c>Apache.Calcite.Cosmos.</c>
    /// with declaring types joined by <c>+</c>, and its name, a property's accessors read as the property.
    /// </summary>
    /// <param name="Type">The type's key.</param>
    /// <param name="Name">The member's name.</param>
    internal readonly record struct RexDeciderMember(string Type, string Name)
    {

        /// <inheritdoc />
        public override string ToString() => Type + "::" + Name;

    }

}
