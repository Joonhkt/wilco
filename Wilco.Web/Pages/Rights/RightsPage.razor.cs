using Wilco.Services;
using Entities.Constants;
using Entities.Models;
using Entities.Validation;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Dialog;
using static Entities.Localization.Text;
using static Entities.Services.RightsLabelRules;

namespace Wilco.Pages.Rights;

/// <summary>Permissions page: state, loading and actions (the markup stays in RightsPage.razor, the labels in RightsLabelRules).</summary>
public sealed partial class RightsPage
{
    private sealed class UserForm
    {
        public string? Id { get; init; }
        public string Login { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string? Email { get; set; }
        public bool Enabled { get; set; } = true;

        /// <summary>New person: direct roles copied from this person.</summary>
        public string? CopyFrom { get; set; }
    }

    private sealed class GroupForm
    {
        public string? Id { get; init; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string? EntraGroupId { get; set; }
    }

    private IReadOnlyList<UserDto> _Users = [];
    /// <summary>Accounts and groups read at least once: before that, an empty list is not "no account" (failed reading).</summary>
    private bool _ListsRead;

    /// <summary>People who came through OpenID or the directory.</summary>
    private IReadOnlyList<ExternalPersonDto> _People = [];

    /// <summary>Group to link, chosen from a person's page ("Link").</summary>
    private ExternalGroupDto? _LinkPrefill;
    private IReadOnlyList<GroupDto> _Groups = [];
    private IReadOnlyList<AssignmentDto> _Assignments = [];
    private IReadOnlyList<DatacenterRef> _Datacenters = [];
    private IReadOnlyList<ClientChoiceDto> _ClientChoices = [];
    private IReadOnlyList<RoleDto> _Roles = [];
    private ErrorDetail? _Error;
    private bool _Loading = true;
    private bool _Busy;

    /// <summary>Removals of an admin role waiting for another admin.</summary>
    private IReadOnlyList<AdminRevocationDto> _Revocations = [];

    /// <summary>Request opened by the mail link (?removal=…), and the reason if the link is not valid.</summary>
    private AdminRevocationDto? _LinkRevocation;

    private string? _LinkError;

    /// <summary>Request opened from the bell or a notification (?request=&lt;id&gt;), and the chosen answer (?answer=accept|refuse).</summary>
    [SupplyParameterFromQuery(Name = "request")]
    public string? RequestId { get; set; }

    [SupplyParameterFromQuery(Name = "answer")]
    public string? Answer { get; set; }

    /// <summary>"This request has already been handled": the opened request is no longer pending (accepted, refused, expired or never seen).</summary>
    private string? _RequestNote;

    /// <summary>Personal link received by mail (single-use token).</summary>
    [SupplyParameterFromQuery(Name = "removal")]
    public string? RevocationToken { get; set; }
    private string _Search = "";

    private (PrincipalType Type, string Id)? _Selected;
    private EffectiveAccessDto? _SelectedAccess;

    /// <summary>"What … can access" of the open page (null: being read).</summary>
    private AccessExplanationDto? _Explanation;
    private UserForm? _UserForm;
    private GroupForm? _GroupForm;
    private string? _FormError;
    private HashSet<string> _Members = [];
    private IReadOnlyList<string> _SeenMembers = [];

    /// <summary>Account of the signed-in admin ("user:&lt;id&gt;" for a local account): their own safeguards.</summary>
    private string? _SelfId;

    /// <summary>"More actions" menu of a person's page open.</summary>
    private bool _MenuOpen;

    private DetailDialog? _PasswordDialog;
    private ObjectUsageDialog? _Usage;
    private GrantAssistant? _Assistant;
    private TemporaryPasswordDto? _Temporary;
    private bool _Copied;

    private string _GrantRole = "";
    private string? _GrantError;

    /// <summary>Quick line: checked boxes (<see cref="GrantScopeRules" />), "All" first; one object group, client or the lab per box.</summary>
    private IReadOnlySet<string> _GrantScopes = new HashSet<string>([GrantScopeRules.All], StringComparer.Ordinal);

    /// <summary>Object groups (Permissions › Objects), offered by the quick line; re-read with the page.</summary>
    private IReadOnlyList<ObjectGroupDto> _ObjectGroups = [];

    /// <summary>Infra admin: checked scopes (<see cref="AdminScopeRules.Global" /> or datacenters), pre-checked from the existing assignments.</summary>
    private IReadOnlySet<string> _AdminScopes = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>"Roles" tab (?tab=roles), "Tokens" (?tab=tokens), otherwise "People".</summary>
    [SupplyParameterFromQuery(Name = "tab")]
    public string? Tab { get; set; }

    private const string RolesTabKey = "roles";
    private const string TokensTabKey = "tokens";
    private const string LinkedTabKey = "linked-groups";
    private const string ObjectsTabKey = "objects";
    private const string PreviewTabKey = "preview";
    private const string PeopleTabKey = "people";

    // Tabs of the bar ("⋯" then icons only); "Test an account" is a separate button.
    private static readonly IReadOnlyList<SheetTab> RightsTabs =
    [
        new(PeopleTabKey, "Personnes", "bi-people"), new(LinkedTabKey, "Groupes reliés", "bi-diagram-3"), new(ObjectsTabKey, "Objets@@droits", "bi-boxes"),
        new(RolesTabKey, "Rôles", "bi-shield-check"),
        new(TokensTabKey, "Clés API/MCP", "bi-key"),
    ];

    private string? CurrentRightsTab =>
        ShowPeople ? PeopleTabKey : ShowLinked ? LinkedTabKey : ShowObjects ? ObjectsTabKey : ShowRoles ? RolesTabKey : ShowTokens ? TokensTabKey : null;

    /// <summary>Person to open (?account=&lt;id&gt;, "Permissions" link of a "To handle" item on the Administration page).</summary>
    [SupplyParameterFromQuery(Name = "account")]
    public string? Account { get; set; }

    /// <summary>Old parameter (?compte=, /droits link): same effect as ?account=, never silently the first person.</summary>
    [SupplyParameterFromQuery(Name = "compte")]
    public string? Compte { get; set; }

    private bool ShowRoles => string.Equals(Tab, RolesTabKey, StringComparison.OrdinalIgnoreCase);
    private bool ShowTokens => string.Equals(Tab, TokensTabKey, StringComparison.OrdinalIgnoreCase);
    private bool ShowLinked => string.Equals(Tab, LinkedTabKey, StringComparison.OrdinalIgnoreCase);
    private bool ShowPreview => string.Equals(Tab, PreviewTabKey, StringComparison.OrdinalIgnoreCase);
    private bool ShowObjects => string.Equals(Tab, ObjectsTabKey, StringComparison.OrdinalIgnoreCase);
    /// <summary>Objects and API/MCP keys read the API on their own and show their own banner: the page's would be a duplicate.</summary>
    private bool TabShowsItsOwnError => !ReadOnly && (ShowObjects || ShowTokens);

    private bool ShowPeople => !ShowRoles && !ShowTokens && !ShowLinked && !ShowPreview && !ShowObjects;

    private UserDto? SelectedUser => _Selected is { Type: PrincipalType.User } s ? _Users.FirstOrDefault(u => u.Id == s.Id) : null;
    private ExternalPersonDto? SelectedPerson => _Selected is { Type: PrincipalType.User } s ? _People.FirstOrDefault(p => p.Id == s.Id) : null;
    private GroupDto? SelectedGroup => _Selected is { Type: PrincipalType.Group } s ? _Groups.FirstOrDefault(g => g.Id == s.Id) : null;

    /// <summary>"Manage permissions": otherwise ("View as" function only) the page is just a list of accounts to "view as".</summary>
    private bool _CanManage;

    /// <summary>?account= designates no one: "Person not found", no page opened.</summary>
    private bool _AccountNotFound;

    /// <summary>Read-only: without "Manage permissions", or in "view as".</summary>
    private bool ReadOnly => !_CanManage || _Access.IsViewingAs;

    /// <summary>Followed address parameters (person, request and answer, mail link); null before the first interactive reading.</summary>
    private (string? Account, string? Request, string? Answer, string? Removal)? _SeenAddress;

    private (string? Account, string? Request, string? Answer, string? Removal) Address => (Account ?? Compte, RequestId, Answer, RevocationToken);

    protected override async Task OnInitializedAsync()
    {
        var user = (await _Auth.GetAuthenticationStateAsync()).User;
        _SelfId = user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        _CanManage = UserRoles.AnyOf(user, UserRoles.ManageRights);
        // Prerender (F5, typed address): the page and the spinner of each part right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        _SeenAddress = Address;
        await FollowAddressAsync(openFirst: true);
    }

    /// <summary>
    ///     Same page, other address (link from the bell, the mail or a person followed from Permissions): Blazor keeps the instance, the page
    ///     then re-reads what the address asks for.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        if (!RendererInfo.IsInteractive || _SeenAddress is not { } seen || seen == Address)
            return;
        _SeenAddress = Address;
        (_LinkRevocation, _LinkError, _RequestNote, _AccountNotFound) = (null, null, null, false);
        await FollowAddressAsync(openFirst: false);
    }

    /// <summary>Mail link (RevocationToken), readings, opened request (OpenRequestAsync) and requested person (Account) of the address.</summary>
    private async Task FollowAddressAsync(bool openFirst)
    {
        if (!ReadOnly && RevocationToken is { Length: > 0 } token)
        {
            var link = await _Api.GetAdminRevocationLinkAsync(token);
            _LinkRevocation = link.Success ? link.Data : null;
            _LinkError = link.Success ? null : link.Error?.Message;
        }

        await LoadAsync();
        await OpenRequestAsync();
        // Requested person: id, login or displayed name; not found or ambiguous, no page opened, never the first one by default.
        if ((Account ?? Compte) is { Length: > 0 } account)
        {
            if (RightsListRules.FindAccount(account, _Users, _People) is { } accountId)
                await SelectAsync(PrincipalType.User, accountId);
            else
                _AccountNotFound = true;
        }
        // Without a requested person: the first active person has their page opened, to see their roles and scopes right away.
        else if (openFirst && !ReadOnly && (_Users.FirstOrDefault(u => u is { Enabled: true, MustChangePassword: false }) ?? (_Users.Count > 0 ? _Users[0] : null)) is { } first)
            await SelectAsync(PrincipalType.User, first.Id);
    }

    /// <summary>
    ///     Access request opened by "Accept" or "Refuse" from a notification: highlighted in the top list and, if the address may
    ///     answer (<see cref="AccessRequestRules.AnswersFromAddress" />), the same window as the list button (only one, never an answer without it).
    ///     No longer pending: we say so.
    /// </summary>
    private async Task OpenRequestAsync()
    {
        if (ReadOnly || RequestId is not { Length: > 0 } id)
            return;
        var request = _Revocations.FirstOrDefault(r => r.Id == id);
        if (request is null || request.Mine)
        {
            _RequestNote = request is null ? T("Cette demande n'attend plus : déjà acceptée, refusée ou expirée.") : T("Vous avez fait cette demande : un autre admin doit y répondre.");
            return;
        }

        if (AccessRequestRules.AnswersFromAddress(request.Gesture, Answer))
            await DecideRevocationAsync(request, Answer == "accept", true);
    }

    private async Task LoadAsync()
    {
        _Loading = true;
        if (ReadOnly)
        {
            // Only the list of accounts is readable without "Manage permissions" (the API would refuse the rest).
            var accounts = await _Api.GetUsersAsync();
            _Loading = false;
            _Error = accounts.Error;
            _Users = accounts.Data ?? _Users;
            _ListsRead |= accounts.Data is not null;
            return;
        }

        var usersTask = _Api.GetUsersAsync();
        var groupsTask = _Api.GetGroupsAsync();
        var assignmentsTask = _Api.GetAssignmentsAsync();
        var rolesTask = _Api.GetRolesAsync();
        var datacentersTask = _Api.GetRightsDatacentersAsync();
        var clientsTask = _Api.GetRightsClientsAsync();
        var peopleTask = _Api.GetExternalPeopleAsync();
        var revocationsTask = _Api.GetAdminRevocationsAsync();
        var objectGroupsTask = _Api.GetObjectGroupsAsync();
        var users = await usersTask;
        var groups = await groupsTask;
        var assignments = await assignmentsTask;
        var roles = await rolesTask;
        var datacenters = await datacentersTask;
        var clients = await clientsTask;
        var people = await peopleTask;
        var revocations = await revocationsTask;
        var objectGroups = await objectGroupsTask;
        _Loading = false;
        // Each reading counts in the banner (Retry); a failed reading keeps what was shown, never an empty list as if read.
        _Error = users.Error ?? groups.Error ?? assignments.Error ?? roles.Error ?? datacenters.Error ?? clients.Error ?? people.Error ?? revocations.Error
                 ?? objectGroups.Error;
        _Users = users.Data ?? _Users;
        _Groups = groups.Data ?? _Groups;
        _Assignments = assignments.Data ?? _Assignments;
        _Roles = roles.Data ?? _Roles;
        _ListsRead |= users.Data is not null && groups.Data is not null;
        _Datacenters = datacenters.Data ?? _Datacenters;
        _ClientChoices = clients.Data ?? _ClientChoices;
        _People = people.Data ?? _People;
        _Revocations = revocations.Data ?? _Revocations;
        _ObjectGroups = objectGroups.Data ?? _ObjectGroups;
        if (_GrantRole.Length > 0 && _Roles.All(r => r.Id != _GrantRole))
            EnsureGrantScope();
        ResetAdminScopes();
        if (_Selected is { } selected)
            await LoadAccessAsync(selected.Type, selected.Id);
    }

    private async Task SelectAsync(PrincipalType type, string id)
    {
        CancelForms();
        _MenuOpen = false;
        _AccountNotFound = false;
        _Selected = (type, id);
        ResetAdminScopes();
        if (ReadOnly)
            return;
        _Members = type == PrincipalType.Group ? RightsListRules.GroupMembers(_Groups, id) : [];
        _SeenMembers = [.. _Members];
        await LoadAccessAsync(type, id);
    }

    private async Task LoadAccessAsync(PrincipalType type, string id)
    {
        (_SelectedAccess, _Explanation) = (null, null);
        // Person who came through OpenID or the directory: their identifier as is (Entra ID oid, "ldap:…", "oidc:…").
        var principal = type == PrincipalType.Group ? "group:" + id : _People.Any(p => p.Id == id) ? id : "user:" + id;
        var accessTask = _Api.GetAccessAsync(principal);
        var explainTask = _Api.GetAccessExplanationAsync(principal);
        var response = await accessTask;
        var explanation = await explainTask;
        // Another person chosen during the reading: their access is never shown under the next one.
        if (_Selected != (type, id))
            return;
        _SelectedAccess = response.Data;
        _Explanation = explanation.Data;
    }

    /// <summary>Click on a person or a group: their page, and on a phone (page below the whole list) the page scrolls down to it.</summary>
    private async Task PickAsync(PrincipalType type, string id)
    {
        await SelectAsync(type, id);
        StateHasChanged();
        await _Js.TryVoidAsync("scrollHelper.reveal", "rt-detail");
    }

    private bool IsSelected(PrincipalType type, string id) => _Selected is { } s && s.Type == type && s.Id == id;

    private void SelectTab(string? tab) =>
        _Navigation.NavigateTo(_Navigation.GetUriWithQueryParameter("tab", tab), replace: true);

    private bool Matches(string text) => string.IsNullOrWhiteSpace(_Search) || text.Contains(_Search.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Search of a row: its name, its identifier or one of the roles it has.</summary>
    private bool MatchesRow(string name, string login, PrincipalType type, string id, IReadOnlyList<string> groupIds) =>
        Matches(name) || Matches(login) || RightsLabelRules.RoleNames(_Assignments, type, id, groupIds, RoleLabel).Any(Matches);

    // ------------------------------------------------------------------------------------------- Comptes

    private void StartNewUser()
    {
        CancelForms();
        _UserForm = new UserForm();
    }

    private void EditUser(UserDto user)
    {
        CancelForms();
        _UserForm = new UserForm { Id = user.Id, Login = user.Login, DisplayName = user.DisplayName, Email = user.Email, Enabled = user.Enabled };
    }

    private void StartNewGroup()
    {
        CancelForms();
        _GroupForm = new GroupForm();
    }

    private void EditGroup(GroupDto group)
    {
        CancelForms();
        _GroupForm = new GroupForm { Id = group.Id, Name = group.Name, Description = group.Description, EntraGroupId = group.EntraGroupId };
    }

    private void CancelForms()
    {
        _UserForm = null;
        _GroupForm = null;
        _FormError = null;
    }

    private async Task SaveUserAsync()
    {
        if (_Busy)
            return;

        if (_UserForm is null)
            return;
        var request = new UserUpsertRequest
        {
            Login = _UserForm.Login.Trim(), DisplayName = _UserForm.DisplayName.Trim(), Email = _UserForm.Email, Enabled = _UserForm.Enabled
        };
        _FormError = RightsValidator.User(request);
        if (_FormError is not null)
            return;

        _Busy = true;
        string? savedId;
        TemporaryPasswordDto? created = null;
        if (_UserForm.Id is { } id)
        {
            var response = await _Api.UpdateUserAsync(id, request);
            if (await PendingAsync(response.Error))
                return;
            _FormError = response.Success ? null : response.Error?.Message;
            savedId = response.Data?.Id;
        }
        else
        {
            var response = await _Api.CreateUserAsync(request);
            // Account that would be born admin: the request waits for another admin.
            if (await PendingAsync(response.Error))
                return;
            _FormError = response.Success ? null : response.Error?.Message;
            created = response.Data;
            savedId = created?.User.Id;
        }

        _Busy = false;
        if (_FormError is not null || savedId is null)
            return;

        if (created is not null && _UserForm.CopyFrom is { } copyFrom)
            await CopyRolesAsync(copyFrom, created.User.Id);
        CancelForms();
        await LoadAsync();
        await SelectAsync(PrincipalType.User, savedId);
        if (created is not null)
            await ShowTemporaryPasswordAsync(created);
    }

    /// <summary>
    ///     "Same roles as": each direct role goes through the API again like a manual entry (rights validated again, no elevation;
    ///     admin role confirmed by another admin); a refusal is shown, the others continue.
    /// </summary>
    private async Task CopyRolesAsync(string fromId, string toId)
    {
        // Copied roles: visible in the account page, without a toast; a request waiting for another admin, yes.
        foreach (var request in RightsLabelRules.CopyRoles(_Assignments, fromId, toId))
        {
            var response = await _Api.GrantAsync(request);
            if (response.Success)
                continue;
            if (response.Error?.Code == ApiErrorCodes.AdminConfirmationPending)
                _Toasts.ShowSuccess(response.Error.Message);
            else
                _Toasts.ShowError(response.Error, T("{0} non repris", RoleLabel(request.Profile)));
        }
    }

    private async Task ResetPasswordAsync(UserDto user)
    {
        if (!await _Dialogs.ConfirmAsync(T("Réinitialiser le mot de passe de {0} ?", user.DisplayName),
                T("Un nouveau mot de passe provisoire remplace l'actuel. La personne devra le changer à sa prochaine connexion ; d'ici là, son compte n'a plus accès à rien, sessions ouvertes comprises. Pour un admin, il part à son adresse vérifiée, sinon un autre admin confirme et le reçoit."), T("Réinitialiser"), true))
            return;

        _Busy = true;
        var response = await _Api.ResetPasswordAsync(user.Id);
        _Busy = false;
        // Admin without a verified address (or without a mail service): the request waits for another admin.
        if (await PendingAsync(response.Error))
            return;
        if (response.Data is { SentByMail: true })
        {
            _Toasts.ShowSuccess(T("Mot de passe provisoire envoyé à l'adresse de {0}", user.DisplayName));
            await LoadAsync();
            return;
        }

        if (!response.Success || response.Data is null)
        {
            _Toasts.ShowError(response.Error, T("Réinitialisation du mot de passe de {0}", user.DisplayName));
            return;
        }

        await LoadAsync();
        await ShowTemporaryPasswordAsync(response.Data);
    }

    private async Task ShowTemporaryPasswordAsync(TemporaryPasswordDto temporary)
    {
        _Temporary = temporary;
        _Copied = false;
        StateHasChanged();
        // Content rendered before the window opens (like DialogContainer).
        await Task.Yield();
        if (_PasswordDialog is not null)
            await _PasswordDialog.ShowAsync();
    }

    private async Task CopyTemporaryPasswordAsync()
    {
        if (_Temporary is { } temporary)
            _Copied = await _Js.InvokeAsync<bool>("clipboardHelper.copy", temporary.Password);
    }

    /// <summary>Window closed: the temporary password does not stay in the circuit's memory.</summary>
    private void ForgetTemporaryPassword()
    {
        _Temporary = null;
        _Copied = false;
    }

    private async Task ToggleEnabledAsync(UserDto user)
    {
        if (user.Enabled && !await _Dialogs.ConfirmAsync(T("Désactiver {0} ?", user.DisplayName),
                T("La personne ne pourra plus se connecter ; une session ouverte se ferme dans les 5 minutes. Ses droits sont conservés."), T("Désactiver"), true))
            return;

        // The whole account is sent: read again first, so that a name or an address changed since the page was opened is not put back.
        var read = await _Api.GetUsersAsync();
        if (read.Data?.FirstOrDefault(u => u.Id == user.Id) is not { } now)
        {
            _Toasts.ShowError(read.Error, T("Lecture impossible"), user.DisplayName);
            await LoadAsync();
            return;
        }

        var response = await _Api.UpdateUserAsync(user.Id, new UserUpsertRequest
        {
            Login = now.Login, DisplayName = now.DisplayName, Email = now.Email, Enabled = !user.Enabled
        });
        ShowResult(response.Success, response.Error, user.Enabled ? T("{0} désactivé", user.DisplayName) : T("{0} réactivé", user.DisplayName));
        await LoadAsync();
    }

    private async Task DeleteUserAsync(UserDto user)
    {
        if (!await _Dialogs.ConfirmAsync(T("Supprimer le compte de {0} ?", user.DisplayName),
                T("Le compte et ses affectations sont supprimés ; l'audit garde la trace de ses actions."), T("Supprimer"), true))
            return;

        var response = await _Api.DeleteUserAsync(user.Id);
        ShowResult(response.Success, response.Error, T("Compte de {0} supprimé", user.DisplayName));
        if (response.Success)
            _Selected = null;
        await LoadAsync();
    }

    // ------------------------------------------------------------------------------------------- Groupes

    private async Task SaveGroupAsync()
    {
        if (_Busy)
            return;

        if (_GroupForm is null)
            return;
        var request = new GroupUpsertRequest { Name = _GroupForm.Name.Trim(), Description = _GroupForm.Description, EntraGroupId = _GroupForm.EntraGroupId };
        _FormError = RightsValidator.Group(request);
        if (_FormError is not null)
            return;

        _Busy = true;
        var response = _GroupForm.Id is { } id ? await _Api.UpdateGroupAsync(id, request) : await _Api.CreateGroupAsync(request);
        _Busy = false;
        if (await PendingAsync(response.Error))
            return;
        if (!response.Success || response.Data is null)
        {
            _FormError = response.Error?.Message;
            return;
        }

        CancelForms();
        await LoadAsync();
        await SelectAsync(PrincipalType.Group, response.Data.Id);
    }

    private void ToggleMember(string userId)
    {
        if (!_Members.Remove(userId))
            _Members.Add(userId);
    }

    private async Task SaveMembersAsync(GroupDto group)
    {
        if (_Busy)
            return;

        _Busy = true;
        var response = await _Api.SetGroupMembersAsync(group.Id, new GroupMembersRequest { UserIds = _Members.ToList(), SeenUserIds = _SeenMembers });
        _Busy = false;
        ShowResult(response.Success, response.Error, T("Membres de {0} enregistrés", group.Name));
        await LoadAsync();
    }

    private async Task DeleteGroupAsync(GroupDto group)
    {
        if (!await _Dialogs.ConfirmAsync(T("Supprimer le groupe {0} ?", group.Name),
                T("Ses membres perdent les droits donnés au groupe ; les comptes eux-mêmes restent."), T("Supprimer"), true))
            return;

        var response = await _Api.DeleteGroupAsync(group.Id);
        ShowResult(response.Success, response.Error, T("Groupe {0} supprimé", group.Name));
        if (response.Success)
            _Selected = null;
        await LoadAsync();
    }

    // ------------------------------------------------------------------------------------------- Affectations

    /// <summary>Existing role, and scope boxes that suit it: "All" first if it gives it, otherwise nothing checked (groups, client) or the lab.</summary>
    private void EnsureGrantScope()
    {
        // Nothing preselected: a role that has disappeared starts again empty.
        if (_GrantRole.Length > 0 && _Roles.All(r => r.Id != _GrantRole))
            _GrantRole = "";
        var offered = QuickScopes(_GrantRole);
        _GrantScopes = offered[0] switch
        {
            ScopeType.All => new HashSet<string>([GrantScopeRules.All], StringComparer.Ordinal),
            ScopeType.Labo => new HashSet<string>([GrantScopeRules.Labo], StringComparer.Ordinal),
            _ => new HashSet<string>(StringComparer.Ordinal)
        };
        _GrantError = null;
    }

    /// <summary>The Infra admin list starts from the existing assignments of the opened person or group.</summary>
    private void ResetAdminScopes() =>
        _AdminScopes = _Selected is { } selected ? AdminScopeRules.Current(_Assignments, selected.Type, selected.Id) : new HashSet<string>(StringComparer.Ordinal);

    private void OnAdminScopesChanged(IReadOnlySet<string> updated) => _AdminScopes = AdminScopeRules.Normalize(_AdminScopes, updated);

    /// <summary>Options of the Infra admin list: global on the first line, apart; the datacenters, greyed out when global is checked.</summary>
    private IReadOnlyList<SelectOption<string>> AdminScopeOptions()
    {
        var global = _AdminScopes.Contains(AdminScopeRules.Global);
        return
        [
            new SelectOption<string>(AdminScopeRules.Global, T("Global (toute l'administration)"))
                { Apart = true, Icon = "bi-globe2", Title = T("Tout, y compris Droits, Paramètres et Certificats : à donner avec soin.") },
            .. _Datacenters.Select(d => new SelectOption<string>(d.Id, d.Name) { Disabled = global, Icon = "bi-buildings" })
        ];
    }

    /// <summary>
    ///     Saves the Infra admin list: one assignment per checked datacenter, a single "all" one if global is checked; what is no
    ///     longer checked is removed (same safeguards as a manual removal: removing an admin waits for another admin). We give first, remove afterwards.
    /// </summary>
    private async Task SaveAdminScopesAsync(PrincipalType type, string id)
    {
        // Double click on "Save": the batch is not sent a second time.
        if (_Busy)
            return;
        var existing = _Assignments.Where(a => a.Profile == Profiles.AdminInfra && a.PrincipalType == type && a.PrincipalId == id).ToList();
        var change = AdminScopeRules.Diff(existing, _AdminScopes);
        _GrantError = null;
        if (change.IsEmpty)
        {
            _Toasts.ShowSuccess(T("Rien à changer"));
            return;
        }

        // Own global removed: refused before any grant, otherwise the datacenter would be given then the removal refused.
        if (AdminScopeRules.RemovesOwnGlobal(change, _SelfId, _Users.FirstOrDefault(u => _SelfId == "user:" + u.Id)?.GroupIds, _Assignments))
        {
            _GrantError = T("Vous ne pouvez pas retirer votre propre droit d'administration : demandez-le à un autre admin.");
            return;
        }

        var role = _Roles.FirstOrDefault(r => r.Id == Profiles.AdminInfra);
        var requests = change.Add.Select(key => AdminScopeRules.Request(type, id, key, _Datacenters.FirstOrDefault(d => d.Id == key)?.Name)).ToList();
        foreach (var request in requests)
            if (RightsValidator.Assignment(request, role?.Functions, role?.Name) is { } invalid)
            {
                _GrantError = invalid;
                return;
            }

        if (change.Remove.Count > 0 && !await _Dialogs.ConfirmAsync(T("Retirer {0} affectation(s) ?", change.Remove.Count),
                ObjectList.Values(change.Remove.Select(ScopeText)), T("Enregistrer"), true))
            return;

        _Busy = true;
        // Grant waiting for another admin: the following ones are sent too, each with its request.
        var waiting = false;
        foreach (var request in requests)
        {
            var response = await _Api.GrantAsync(request);
            if (response.Error?.Code == ApiErrorCodes.AdminConfirmationPending)
            {
                _Toasts.ShowSuccess(response.Error.Message);
                waiting = true;
                continue;
            }

            if (!response.Success)
            {
                _Busy = false;
                _GrantError = response.Error?.Message;
                await LoadAsync();
                return;
            }
        }

        var pending = false;
        foreach (var assignment in change.Remove)
        {
            var response = await _Api.RevokeAsync(assignment.Id);
            if (response is { Success: true, Data.Pending: true })
                pending = true;
            else if (!response.Success)
            {
                _GrantError = response.Error?.Message;
                break;
            }
        }

        _Busy = false;
        if (waiting)
            CancelForms();
        if (_GrantError is null && (pending || !waiting))
            _Toasts.ShowSuccess(pending ? T("Demande envoyée : un autre admin doit confirmer le retrait") : T("Admin infra enregistré"));
        await LoadAsync();
    }

    /// <summary>Object groups re-read (after a save or a deletion in the Objects tab): the quick line offers them.</summary>
    private async Task LoadObjectGroupsAsync() => _ObjectGroups = (await _Api.GetObjectGroupsAsync()).Data ?? _ObjectGroups;

    private Task OpenGroupUsageAsync(string groupId, string name) => _Usage?.OpenAsync(ObjectMemberType.Group, groupId, name) ?? Task.CompletedTask;

    /// <summary>Line of "Where is it used?": the page of the person or group of people, or the keys tab.</summary>
    private async Task OpenHolderAsync(ObjectHolderDto holder)
    {
        if (holder.Kind == ObjectHolderKind.Key)
        {
            SelectTab(TokensTabKey);
            return;
        }

        SelectTab(null);
        await PickAsync(holder.Kind == ObjectHolderKind.PeopleGroup ? PrincipalType.Group : PrincipalType.User, holder.Id);
    }

    /// <summary>Opens the assistant for the person or group, with the role and groups already chosen in the quick line.</summary>
    private Task OpenAssistantAsync(PrincipalType type, string id)
    {
        var groupIds = _GrantScopes.Where(k => k.StartsWith("group:", StringComparison.Ordinal)).Select(k => k[6..]).ToHashSet(StringComparer.Ordinal);
        return _Assistant?.OpenAsync(GrantAssistantRules.WhoKey(type, id), _GrantRole, groupIds) ?? Task.CompletedTask;
    }

    private void OnGrantRoleChanged()
    {
        ResetAdminScopes();
        EnsureGrantScope();
    }

    private void OnGrantScopesChanged(IReadOnlySet<string> updated)
    {
        _GrantError = null;
        _GrantScopes = GrantScopeRules.Normalize(_GrantScopes, updated);
    }

    /// <summary>
    ///     Boxes of the quick line: "All" apart at the top, then the object groups (those of the datacenters first, with their
    ///     number of objects), then the clients and the lab for the roles that give them; everything is greyed out while "All" is checked.
    /// </summary>
    private IReadOnlyList<SelectOption<string>> GrantScopeOptions()
    {
        var offered = QuickScopes(_GrantRole);
        var all = _GrantScopes.Contains(GrantScopeRules.All);
        var options = new List<SelectOption<string>>();
        if (offered.Contains(ScopeType.All))
            options.Add(new SelectOption<string>(GrantScopeRules.All, T("Tout")) { Apart = true, Icon = "bi-globe2", Title = T("Tout, y compris ce qui sera créé plus tard : à donner avec soin.") });
        if (offered.Contains(ScopeType.Group))
            options.AddRange(_ObjectGroups.Select(g => new SelectOption<string>(GrantScopeRules.GroupKey(g.Id), g.Name)
            {
                Disabled = all, Icon = g.BuiltIn ? "bi-buildings" : "bi-folder2-open",
                Hint = g.BuiltIn ? T("tout le datacenter") : Words.N(g.Members.Count, T("objet"), T("objets"))
            }));
        if (offered.Contains(ScopeType.Client))
            options.AddRange(_ClientChoices.Select(c => new SelectOption<string>(GrantScopeRules.ClientKey(c.Code), c.Name)
                { Disabled = all, Icon = "bi-person-vcard", Hint = T("client") }));
        if (offered.Contains(ScopeType.Labo))
            options.Add(new SelectOption<string>(GrantScopeRules.Labo, T("Le labo")) { Disabled = all, Icon = "bi-flask" });
        return options;
    }

    private IReadOnlyList<ScopeType> QuickScopes(string roleId) => RightsLabelRules.QuickScopes(roleId, _Roles);

    private async Task GrantAsync(PrincipalType type, string id)
    {
        // Double click on "Give": the second click arrives before the button is greyed out; it does not give the same right again.
        if (_Busy)
            return;
        var role = _Roles.FirstOrDefault(r => r.Id == _GrantRole);
        var requests = GrantScopeRules.Requests(type, id, _GrantRole, _GrantScopes, _ObjectGroups, _ClientChoices, _Assignments);
        if (requests.Count == 0)
        {
            _GrantError = _GrantScopes.Count == 0 ? T("Cochez « Tout » ou au moins un groupe d'objets.") : T("Déjà donné : rien à ajouter.");
            return;
        }

        foreach (var request in requests)
            if (RightsValidator.Assignment(request, role?.Functions, role?.Name) is { } invalid)
            {
                _GrantError = invalid;
                return;
            }

        _Busy = true;
        // One assignment per box: the first one refused stops, those already given remain (the page re-reads and shows it); one that
        // waits for another admin does not stop the following ones (each gets its request).
        var waiting = false;
        foreach (var request in requests)
        {
            var response = await _Api.GrantAsync(request);
            if (response.Error?.Code == ApiErrorCodes.AdminConfirmationPending)
            {
                _Toasts.ShowSuccess(response.Error.Message);
                waiting = true;
                continue;
            }

            if (!response.Success)
            {
                _Busy = false;
                _GrantError = response.Error?.Message;
                await LoadAsync();
                return;
            }
        }

        _Busy = false;
        if (waiting)
            CancelForms();
        await LoadAsync();
    }

    private async Task RevokeAsync(AssignmentDto assignment)
    {
        if (!await _Dialogs.ConfirmAsync(T("Retirer cette affectation ?"), T("{0} sur {1}.", RoleLabel(assignment.Profile), ScopeText(assignment)), T("Retirer"), true))
            return;
        var response = await _Api.RevokeAsync(assignment.Id);
        // Admin role: nothing is removed before another admin confirms.
        if (response is { Success: true, Data.Pending: true })
            _Toasts.ShowSuccess(T("Demande envoyée : un autre admin doit confirmer le retrait"));
        else
            ShowResult(response.Success, response.Error, T("Affectation retirée"));
        await LoadAsync();
    }

    /// <summary>Confirm (the role is removed) or refuse an admin removal; through the mail link if it opened the page on this request.</summary>
    private async Task DecideRevocationAsync(AdminRevocationDto request, bool confirm, bool askRefusal = false)
    {
        // Accepting an access request: the 4-digit code opens on the request line (no extra window).
        if (confirm && request.Gesture == AdminGesture.GroupArrival)
        {
            _CodeFor = (request.Id, "list");
            return;
        }

        var revoke = request.Gesture == AdminGesture.RoleRevoke;
        // A displayed name can be chosen by its account: the login says who it is.
        var (principal, asker) = (RightsListRules.WithLogin(_Users, request.PrincipalId, request.PrincipalName),
            RightsListRules.WithLogin(_Users, request.RequestedById, request.RequestedByName));
        // Refusal coming from a notification link: a window confirms it (a link never refuses without it having been seen).
        if (!confirm && askRefusal && !await _Dialogs.ConfirmAsync(T("Refuser : {0} ?", request.Summary), T("Demandé par {0}. Rien ne change pour {1}.", asker, principal),
                T("Refuser"), true))
            return;
        if (confirm && !await (revoke
                ? _Dialogs.ConfirmAsync(T("Retirer {0} à {1} ?", request.RoleName, principal),
                    T("Demandé par {0}. Le rôle est retiré tout de suite.", asker), T("Retirer"), true)
                : request.Gesture == AdminGesture.PasswordReset
                ? _Dialogs.ConfirmAsync(T("{0} ?", request.Summary),
                    T("Demandé par {0}. Le mot de passe provisoire s'affiche à vous seul, une fois : remettez-le à {1} par un canal sûr.", asker, principal), T("Confirmer"), true)
                : _Dialogs.ConfirmAsync(T("{0} ?", request.Summary), RightsLabelRules.AdminChange(request, asker), T("Confirmer"), true)))
            return;
        _Busy = true;
        var viaLink = RevocationToken is { Length: > 0 } && _LinkRevocation?.Id == request.Id;
        var response = viaLink
            ? await _Api.DecideAdminRevocationLinkAsync(RevocationToken!, confirm)
            : await _Api.DecideAdminRevocationAsync(request.Id, confirm);
        _Busy = false;
        ShowResult(response.Success, response.Error, revoke
            ? confirm ? T("{0} retiré à {1}", request.RoleName, request.PrincipalName) : T("Retrait refusé : {0} garde {1}", request.PrincipalName, request.RoleName)
            : confirm ? T("Fait : {0}", request.Summary) : T("Refusé : {0}", request.Summary));
        // The temporary password is shown once below, it does not stay in the page.
        if (viaLink && response.Data is { } decided)
            _LinkRevocation = decided with { TemporaryPassword = null };
        await LoadAsync();
        // Password of an admin without a verified address: shown to the one who confirms, only once.
        if (response.Data is { TemporaryPassword: { Length: > 0 } password })
            await ShowTemporaryPasswordAsync(new TemporaryPasswordDto
            {
                User = RightsListRules.CreatedAccount(_Users, request.PrincipalId, request.PrincipalName),
                Password = password
            });
    }

    /// <summary>Access request whose acceptance code is being typed, and where it was accepted: the same request can be on screen twice.</summary>
    private (string Id, string Place)? _CodeFor;

    /// <summary>Answer to "Accept" with the code: the toast answers, the page re-reads itself (the request goes away, "New administrator" is logged).</summary>
    private async Task CodeAnsweredAsync(AdminRevocationDto request, ApiResponse<AdminRevocationDto> response)
    {
        _CodeFor = null;
        ShowResult(response.Success, response.Error, T("Fait : {0}", request.Summary));
        if (response.Success && _LinkRevocation?.Id == request.Id && response.Data is { } decided)
            _LinkRevocation = decided;
        await LoadAsync();
    }

    /// <summary>Cancel one's own request: nothing changes, the other admins can no longer confirm it.</summary>
    private async Task CancelRevocationAsync(AdminRevocationDto request)
    {
        if (_Busy)
            return;

        _Busy = true;
        var response = await _Api.CancelAdminRevocationAsync(request.Id);
        _Busy = false;
        ShowResult(response.Success, response.Error, T("Demande annulée : {0}", request.Gesture == AdminGesture.RoleRevoke
            ? T("Retirer {0} à {1}", request.RoleName, request.PrincipalName) : request.Summary));
        await LoadAsync();
    }

    // ------------------------------------------------------------------------------------------- View as

    /// <summary>"View as": the start is logged in the audit (before the header makes the API read-only), the end on return.</summary>
    private Task ViewAsAsync(UserDto user) => ViewAsPrincipalAsync("user:" + user.Id, user.DisplayName);

    /// <summary>A send in progress: a second click is ignored.</summary>
    private bool _Sending;

    private async Task ViewAsPrincipalAsync(string principal, string displayName)
    {
        if (_Sending)
            return;

        _Sending = true;
        try
        {
            var started = await _Api.StartViewAsAsync(principal);
            if (!started.Success)
            {
                _Toasts.ShowError(started.Error, T("Voir comme {0}", displayName));
                return;
            }

            _ViewAs.Start(principal, displayName);
            await _Access.ReloadAsync();
            _Navigation.NavigateTo(_Access.HomeSpace switch
            {
                Spaces.Labo => "/lab",
                Spaces.Clients => "/clients",
                _ => "/"
            });
        }
        finally
        {
            _Sending = false;
        }
    }

    // ------------------------------------------------------------------------------------------- Safeguards (the API checks again)

    /// <summary>The account of the signed-in admin: it does not disable, delete or reset itself.</summary>
    private bool IsSelf(UserDto user) => _SelfId == "user:" + user.Id;

    /// <summary>Own direct Infra admin on "all": only another admin can remove it.</summary>
    private bool IsOwnAdmin(AssignmentDto assignment) =>
        assignment is { PrincipalType: PrincipalType.User, Profile: Profiles.AdminInfra, ScopeType: ScopeType.All } && _SelfId == "user:" + assignment.PrincipalId;

    // ------------------------------------------------------------------------------------------- Labels

    private void ShowResult(bool success, ErrorDetail? error, string message)
    {
        // Action that would take admin away from someone: the request goes to another admin (green toast, said by ShowError).
        if (success)
            _Toasts.ShowSuccess(message);
        else
            _Toasts.ShowError(error, message);
    }

    /// <summary>
    ///     Form submitted, but the action would take admin away from someone: nothing is done, the request waits for another admin (toast, form
    ///     closed, request shown at the top).
    /// </summary>
    private async Task<bool> PendingAsync(ErrorDetail? error)
    {
        if (error?.Code != ApiErrorCodes.AdminConfirmationPending)
            return false;
        _Busy = false;
        _Toasts.ShowSuccess(error.Message);
        CancelForms();
        await LoadAsync();
        return true;
    }

    private string GroupName(string id) => _Groups.FirstOrDefault(g => g.Id == id)?.Name ?? id;

    /// <summary>People who came without any right: those to handle, at the top of the list.</summary>
    private IReadOnlyList<ExternalPersonDto> Pending => [.. _People.Where(p => !HasRights(p))];

    /// <summary>Local accounts without any role (neither their own nor through a group): filed under "No permissions".</summary>
    private IReadOnlyList<UserDto> LocalPending => [.. _Users.Where(u => RightsListRules.HasNoRole(u, _Assignments))];

    /// <summary>"Link" a group of the person: the Linked groups tab opens on this group.</summary>
    private void LinkFromPerson(ExternalGroupDto group)
    {
        _LinkPrefill = group;
        SelectTab(LinkedTabKey);
    }

    private async Task LinkedChangedAsync()
    {
        _LinkPrefill = null;
        await LoadAsync();
    }

    private sealed record CsvRow(string Kind, string Name, string Login, string? Email, string Source, string Roles, bool Active);

    /// <summary>The rows of the list as filtered by the search: local accounts, people who came through OpenID or the directory, groups, with their roles.</summary>
    private string BuildCsv()
    {
        var rows = new List<CsvRow>();
        rows.AddRange(_Users.Where(u => MatchesRow(u.DisplayName, u.Login, PrincipalType.User, u.Id, u.GroupIds))
            .Select(u => new CsvRow(T("Compte local"), u.DisplayName, u.Login, u.Email, T("Local"), RolesSummary(PrincipalType.User, u.Id, u.GroupIds), u.Enabled)));
        rows.AddRange(_People.Where(p => MatchesRow(p.DisplayName, p.Login, PrincipalType.User, p.Id, LinkedGroupIds(p)))
            .Select(p => new CsvRow(T("Personne"), p.DisplayName, p.Login, p.Email, p.SourceLabel, HasRights(p) ? RolesSummary(PrincipalType.User, p.Id, LinkedGroupIds(p)) : T("Sans droit"), true)));
        rows.AddRange(_Groups.Where(g => Matches(g.Name) || RightsLabelRules.RoleNames(_Assignments, PrincipalType.Group, g.Id, [], RoleLabel).Any(Matches))
            .Select(g => new CsvRow(T("Groupe"), g.Name, "", null, GroupSource(g), RolesSummary(PrincipalType.Group, g.Id, []), true)));
        return CsvExport.Build(rows,
        [
            new CsvColumn<CsvRow>(T("Type"), r => r.Kind), new(T("Nom"), r => r.Name), new(T("Identifiant"), r => r.Login), new(T("Courriel"), r => r.Email),
            new(T("Source"), r => r.Source), new(T("Rôles"), r => r.Roles), new(T("Actif"), r => r.Active)
        ]);
    }

    /// <summary>Name of a role of the page (custom ones included).</summary>
    private string RoleLabel(string roleId) => _Roles.FirstOrDefault(r => r.Id == roleId)?.Name ?? ProfileLabel(roleId);

    /// <summary>Subtitle of a person in the list: their roles (two at most, then "+N"), or their identifier in read-only.</summary>
    private string UserSubtitle(UserDto user)
    {
        var text = ReadOnly ? user.Login : RolesSummary(PrincipalType.User, user.Id, user.GroupIds);
        return user.Enabled ? text : text + T(" · désactivé");
    }

    /// <summary>
    ///     Subtitle of a group: its members (local accounts), where it comes from, its roles. Linked group: the people who "already came", the
    ///     word and number of the Linked groups tab (never "0 members" when the directory has some).
    /// </summary>
    private string GroupSubtitle(GroupDto group)
    {
        var count = group.MemberIds.Count + group.PeopleCount;
        var people = string.IsNullOrEmpty(group.SourceLabel) ? Words.N(count, T("membre"), T("membres")) : Words.N(count, T("déjà venu"), T("déjà venus"));
        var text = $"{people} · {GroupSource(group)}";
        return RolesSummary(PrincipalType.Group, group.Id, []) is { Length: > 0 } roles && roles != T("aucun rôle") ? $"{text} · {roles}" : text;
    }

    /// <summary>People who came through a linked group (OpenID or directory).</summary>
    private IReadOnlyList<string> ViaGroup(GroupDto group) =>
        [.. _People.Where(p => p.Groups.Any(g => g.LinkedGroupId == group.Id)).Select(p => p.DisplayName)];

    /// <summary>For the other pages (account, lab): same labels as in the Permissions page.</summary>
    internal static string RoleLabel(string roleId, IReadOnlyDictionary<string, string> names) => RightsLabelRules.RoleLabel(roleId, names);

    internal static string ProfileLabel(string profile) => RightsLabelRules.ProfileLabel(profile);

    internal static string CapabilityLabel(string capability) => RightsLabelRules.CapabilityLabel(capability);

    internal static string GrantScopeText(AccessGrant grant) => RightsLabelRules.GrantScopeText(grant);

    internal static string SpaceLabel(string space) => RightsLabelRules.SpaceLabel(space);

    private bool IsBlocked(string id, IReadOnlyList<string> groupIds) => RightsLabelRules.IsBlocked(id, groupIds, _Assignments);

    private bool HasRights(ExternalPersonDto person) => RightsLabelRules.HasRights(person, _Assignments);

    private string RolesSummary(PrincipalType type, string id, IReadOnlyList<string> groupIds) => RightsLabelRules.RolesSummary(_Assignments, type, id, groupIds, RoleLabel);
}
