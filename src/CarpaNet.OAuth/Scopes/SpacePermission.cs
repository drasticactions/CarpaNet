using System;
using System.Collections.Generic;

namespace CarpaNet.OAuth.Scopes;

/// <summary>
/// Actions that can be granted with a <c>space:</c> scope.
/// </summary>
[Flags]
public enum SpaceActions
{
    /// <summary>No actions. Not valid in a scope.</summary>
    None = 0,

    /// <summary>Read the user's own repo in the space (<c>read_self</c>).</summary>
    ReadSelf = 1,

    /// <summary>Read every repo in the space (<c>read</c>), which implies <see cref="ReadSelf"/>.</summary>
    Read = 2,

    /// <summary>Create records (<c>create</c>).</summary>
    Create = 4,

    /// <summary>Update records (<c>update</c>).</summary>
    Update = 8,

    /// <summary>Delete records (<c>delete</c>).</summary>
    Delete = 16,

    /// <summary>The actions granted when none are given.</summary>
    Default = Read | Create | Update | Delete,

    /// <summary>Every action.</summary>
    All = ReadSelf | Default,
}

/// <summary>
/// Space management operations that can be granted with a <c>space:</c> scope.
/// </summary>
[Flags]
public enum SpaceManageOps
{
    /// <summary>No operations.</summary>
    None = 0,

    /// <summary>Create spaces (<c>create</c>).</summary>
    Create = 1,

    /// <summary>Update spaces (<c>update</c>).</summary>
    Update = 2,

    /// <summary>Delete spaces (<c>delete</c>).</summary>
    Delete = 4,

    /// <summary>Every operation.</summary>
    All = Create | Update | Delete,
}

/// <summary>
/// The <c>space:&lt;type|*&gt;[?authority=…&amp;skey=…&amp;collection=…&amp;action=…&amp;manage=…]</c> permission scope.
/// </summary>
public sealed class SpacePermission : IAtprotoOAuthScope
{
    /// <summary>
    /// The scope prefix.
    /// </summary>
    public const string Prefix = "space";

    /// <summary>
    /// The authority value naming the granting user.
    /// </summary>
    public const string SelfAuthority = "self";

    private static readonly (SpaceActions Action, string Name)[] ActionNames =
    {
        (SpaceActions.ReadSelf, "read_self"),
        (SpaceActions.Read, "read"),
        (SpaceActions.Create, "create"),
        (SpaceActions.Update, "update"),
        (SpaceActions.Delete, "delete"),
    };

    private static readonly (SpaceManageOps Op, string Name)[] ManageNames =
    {
        (SpaceManageOps.Create, "create"),
        (SpaceManageOps.Update, "update"),
        (SpaceManageOps.Delete, "delete"),
    };

    private readonly string[]? _collections;

    /// <summary>
    /// Creates a space permission.
    /// </summary>
    /// <param name="spaceType">The space type NSID, or <c>*</c>.</param>
    /// <param name="authority">The authority DID, <c>self</c> (default) or <c>*</c>.</param>
    /// <param name="spaceKey">The space key, or <c>*</c> (default).</param>
    /// <param name="collections">The collections writes may target, or null for none.</param>
    /// <param name="actions">The granted actions.</param>
    /// <param name="manage">The granted management operations.</param>
    /// <exception cref="ArgumentException">A value is not valid.</exception>
    public SpacePermission(
        string spaceType,
        string authority = SelfAuthority,
        string spaceKey = ScopeHelpers.Wildcard,
        IEnumerable<string>? collections = null,
        SpaceActions actions = SpaceActions.Default,
        SpaceManageOps manage = SpaceManageOps.None)
    {
        if (!IsTypeParam(spaceType))
        {
            throw new ArgumentException($"Invalid space type: '{spaceType}'", nameof(spaceType));
        }

        if (!IsAuthorityParam(authority))
        {
            throw new ArgumentException($"Invalid space authority: '{authority}'", nameof(authority));
        }

        if (!IsKeyParam(spaceKey))
        {
            throw new ArgumentException($"Invalid space key: '{spaceKey}'", nameof(spaceKey));
        }

        if (actions == SpaceActions.None || (actions & ~SpaceActions.All) != 0)
        {
            throw new ArgumentException($"Invalid space actions: {actions}", nameof(actions));
        }

        if ((manage & ~SpaceManageOps.All) != 0)
        {
            throw new ArgumentException($"Invalid space manage operations: {manage}", nameof(manage));
        }

        SpaceType = spaceType;
        Authority = authority;
        SpaceKey = spaceKey;
        _collections = collections == null ? null : ScopeHelpers.ToValidatedArray(collections, IsCollectionParam, nameof(collections));
        Actions = actions;
        Manage = manage;
    }

    /// <summary>The space type NSID, or <c>*</c>.</summary>
    public string SpaceType { get; }

    /// <summary>The authority DID, <c>self</c> or <c>*</c>.</summary>
    public string Authority { get; }

    /// <summary>The space key, or <c>*</c>.</summary>
    public string SpaceKey { get; }

    /// <summary>The collections writes may target, or null for none.</summary>
    public IReadOnlyList<string>? Collections => _collections;

    /// <summary>The granted actions.</summary>
    public SpaceActions Actions { get; }

    /// <summary>The granted management operations.</summary>
    public SpaceManageOps Manage { get; }

    /// <summary>
    /// Whether this permission allows an action on a space. <paramref name="collection"/> is required for writes;
    /// <c>*</c> only matches a grant covering every collection. An unresolved <c>self</c> authority matches nothing.
    /// </summary>
    public bool Matches(string spaceType, string authority, string spaceKey, SpaceActions action, string? collection = null)
    {
        if (!MatchesSpace(spaceType, authority, spaceKey))
        {
            return false;
        }

        switch (action)
        {
            case SpaceActions.Read:
                return (Actions & SpaceActions.Read) != 0;
            case SpaceActions.ReadSelf:
                return (Actions & (SpaceActions.Read | SpaceActions.ReadSelf)) != 0;
            case SpaceActions.Create:
            case SpaceActions.Update:
            case SpaceActions.Delete:
                return (Actions & action) != 0 && collection != null && CollectionAllows(collection);
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether this permission allows a management operation on a space.
    /// </summary>
    public bool MatchesManage(string spaceType, string authority, string spaceKey, SpaceManageOps op)
    {
        return MatchesSpace(spaceType, authority, spaceKey) &&
               op != SpaceManageOps.None && (op & (op - 1)) == 0 &&
               (Manage & op) != 0;
    }

    /// <summary>
    /// Resolves a <c>self</c> authority to the granting user's DID.
    /// </summary>
    public SpacePermission WithResolvedAuthority(string userDid)
    {
        return Authority != SelfAuthority
            ? this
            : new SpacePermission(SpaceType, userDid, SpaceKey, _collections, Actions, Manage);
    }

    /// <summary>
    /// Fills in a space type's declared collections when the grant names none.
    /// </summary>
    public SpacePermission WithDefaultCollections(IReadOnlyList<string> collections)
    {
        return _collections != null || collections.Count == 0
            ? this
            : new SpacePermission(SpaceType, Authority, SpaceKey, collections, Actions, Manage);
    }

    /// <summary>
    /// Parses a <c>space:</c> scope string.
    /// </summary>
    /// <returns>True when the scope is a valid <c>space:</c> scope.</returns>
    public static bool TryParse(string? scope, out SpacePermission? permission)
    {
        permission = null;
        if (!ScopeStringSyntax.IsScopeStringFor(scope, Prefix))
        {
            return false;
        }

        var syntax = ScopeStringSyntax.Parse(scope!);
        if (syntax == null || !syntax.HasOnlyKeys("spaceType", "authority", "skey", "collection", "action", "manage"))
        {
            return false;
        }

        if (!syntax.TryGetPositionalSingle("spaceType", out var spaceType) || spaceType == null || !IsTypeParam(spaceType))
        {
            return false;
        }

        if (!syntax.TryGetSingle("authority", out var authority) || (authority != null && !IsAuthorityParam(authority)))
        {
            return false;
        }

        if (!syntax.TryGetSingle("skey", out var spaceKey) || (spaceKey != null && !IsKeyParam(spaceKey)))
        {
            return false;
        }

        var collections = syntax.GetMulti("collection");
        if (collections != null && !collections.TrueForAll(IsCollectionParam))
        {
            return false;
        }

        var actions = SpaceActions.Default;
        var actionValues = syntax.GetMulti("action");
        if (actionValues != null)
        {
            actions = SpaceActions.None;
            foreach (var value in actionValues)
            {
                var action = ParseName(ActionNames, value);
                if (action == SpaceActions.None)
                {
                    return false;
                }

                actions |= action;
            }
        }

        var manage = SpaceManageOps.None;
        var manageValues = syntax.GetMulti("manage");
        if (manageValues != null)
        {
            foreach (var value in manageValues)
            {
                var op = ParseName(ManageNames, value);
                if (op == SpaceManageOps.None)
                {
                    return false;
                }

                manage |= op;
            }
        }

        permission = new SpacePermission(spaceType, authority ?? SelfAuthority, spaceKey ?? ScopeHelpers.Wildcard, collections, actions, manage);
        return true;
    }

    /// <summary>
    /// Parses a <c>space:</c> scope string.
    /// </summary>
    /// <exception cref="FormatException">The scope is not a valid <c>space:</c> scope.</exception>
    public static SpacePermission Parse(string scope)
    {
        return TryParse(scope, out var permission)
            ? permission!
            : throw new FormatException($"Invalid space scope: '{scope}'");
    }

    /// <summary>
    /// Gets the narrowest scope string that allows an action on a space. The input is not validated.
    /// </summary>
    public static string ScopeNeededFor(string spaceType, string authority, string spaceKey, SpaceActions action, string? collection = null)
    {
        var collections = action is SpaceActions.Read or SpaceActions.ReadSelf || collection == null ? null : new[] { collection };
        return Format(spaceType, authority, spaceKey, collections, action, SpaceManageOps.None);
    }

    /// <summary>
    /// Gets the narrowest scope string that allows a management operation on a space. The input is not validated.
    /// </summary>
    public static string ScopeNeededForManage(string spaceType, string authority, string spaceKey, SpaceManageOps op)
    {
        return Format(spaceType, authority, spaceKey, null, SpaceActions.ReadSelf, op);
    }

    /// <inheritdoc/>
    public override string ToString() => Format(SpaceType, Authority, SpaceKey, _collections, Actions, Manage);

    private static string Format(string spaceType, string authority, string spaceKey, string[]? collections, SpaceActions actions, SpaceManageOps manage)
    {
        var parameters = new List<KeyValuePair<string, string>>();
        if (authority != SelfAuthority)
        {
            parameters.Add(new KeyValuePair<string, string>("authority", authority));
        }

        if (spaceKey != ScopeHelpers.Wildcard)
        {
            parameters.Add(new KeyValuePair<string, string>("skey", spaceKey));
        }

        if (collections != null)
        {
            foreach (var collection in ScopeHelpers.NormalizeWildcardList(collections))
            {
                parameters.Add(new KeyValuePair<string, string>("collection", collection));
            }
        }

        if (actions != SpaceActions.Default)
        {
            foreach (var (action, name) in ActionNames)
            {
                if ((actions & action) != 0)
                {
                    parameters.Add(new KeyValuePair<string, string>("action", name));
                }
            }
        }

        foreach (var (op, name) in ManageNames)
        {
            if ((manage & op) != 0)
            {
                parameters.Add(new KeyValuePair<string, string>("manage", name));
            }
        }

        return ScopeStringSyntax.Format(Prefix, spaceType, parameters);
    }

    private bool MatchesSpace(string spaceType, string authority, string spaceKey)
    {
        return (SpaceType == ScopeHelpers.Wildcard || SpaceType == spaceType) &&
               (Authority == ScopeHelpers.Wildcard || Authority == authority) &&
               (SpaceKey == ScopeHelpers.Wildcard || SpaceKey == spaceKey);
    }

    private bool CollectionAllows(string collection)
    {
        return _collections != null &&
               (ScopeHelpers.Contains(_collections, ScopeHelpers.Wildcard) || ScopeHelpers.Contains(_collections, collection));
    }

    private static T ParseName<T>((T Value, string Name)[] names, string value)
        where T : struct
    {
        foreach (var (v, name) in names)
        {
            if (name == value)
            {
                return v;
            }
        }

        return default;
    }

    private static bool IsTypeParam(string value) => value == ScopeHelpers.Wildcard || AtprotoSyntax.IsNsid(value);

    private static bool IsAuthorityParam(string value) => value == ScopeHelpers.Wildcard || value == SelfAuthority || ATSyntax.IsDid(value);

    private static bool IsKeyParam(string value) => value == ScopeHelpers.Wildcard || ATSyntax.IsRecordKey(value);

    private static bool IsCollectionParam(string value) => value == ScopeHelpers.Wildcard || AtprotoSyntax.IsNsid(value);
}
