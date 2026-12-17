namespace DndMcp.Hosting;

/// <summary>
/// Marks an array parameter whose items hold a field the argument guard checks as <see cref="Type"/>: for each item of
/// the parameter, the guard checks that <see cref="Field"/> against that type's JSON schema, then test-deserializes it as
/// that type. The sibling of <see cref="CheckedAsAttribute"/> for a field that sits inside a typed item, such as
/// <c>balance_simulate</c>'s <c>party[].features</c>, which is published untyped to keep the tool's schema small.
/// <see cref="ToolArgumentGuard"/> implements it; a parameter that shares another's shape
/// (<see cref="SameShapeAsAttribute"/>) is checked the same way through that parameter, not by a second attribute.
/// </summary>
/// <param name="field">The item's field name as published (snake_case), e.g. <c>"features"</c>.</param>
/// <param name="type">The CLR type the field binds as, e.g. <c>typeof(FeatureSpec[])</c>.</param>
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = true)]
internal sealed class CheckedFieldAttribute(string field, Type type) : Attribute
{
    public string Field { get; } = field;

    public Type Type { get; } = type;
}
