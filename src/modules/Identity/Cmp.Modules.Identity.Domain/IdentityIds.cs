namespace Cmp.Modules.Identity.Domain;

/// <summary>Identificador del Principal Global de Identidad (UUID v7, constitution §6.2).</summary>
public readonly record struct UserId(Guid Value)
{
    public static UserId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

/// <summary>Identificador de una membresía empresa-usuario (UUID v7, Doc 04 §2.1).</summary>
public readonly record struct MembershipId(Guid Value)
{
    public static MembershipId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

/// <summary>Identificador de una invitación (UUID v7, Doc 04 §5.1).</summary>
public readonly record struct InvitationId(Guid Value)
{
    public static InvitationId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

/// <summary>Identificador de una sesión base global (UUID v7, Doc 04 §4.3).</summary>
public readonly record struct SessionId(Guid Value)
{
    public static SessionId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

/// <summary>Identificador de un factor MFA enrolado (UUID v7, Doc 04 §2.1).</summary>
public readonly record struct MfaFactorId(Guid Value)
{
    public static MfaFactorId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

/// <summary>Identificador de un token de recuperación de contraseña (UUID v7, Doc 04 §5.2).</summary>
public readonly record struct PasswordRecoveryTokenId(Guid Value)
{
    public static PasswordRecoveryTokenId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}
