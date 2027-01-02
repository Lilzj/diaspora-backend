using System.Collections.Frozen;

namespace Diaspora.Application.Identity.Validation;

/// <summary>
/// Translations for every key in <see cref="IdentityMessageKeys"/>.
/// <para>
/// Held in code rather than in resx files: the catalogue is small, ships with the module
/// it belongs to, and stays diff-reviewable alongside the validators that use it. Adding
/// a language is a dictionary entry. If translation ever moves to a service, only the
/// provider behind <c>ILocalizedMessageProvider</c> changes.
/// </para>
/// <para>
/// English, French, Portuguese and Arabic cover the largest share of Diaspora's early
/// corridors. Any key missing from a language falls back to English.
/// </para>
/// </summary>
public static class IdentityMessageCatalog
{
    public const string DefaultLanguage = "en";

    private static readonly FrozenDictionary<string, FrozenDictionary<string, string>> Translations =
        BuildTranslations();

    public static IReadOnlyCollection<string> SupportedLanguages => Translations.Keys;

    /// <summary>
    /// Resolves a key for a language tag, narrowing "pt-BR" to "pt" before falling back
    /// to English, then to the key itself so a gap is visible rather than silent.
    /// </summary>
    public static string Resolve(string key, string? language)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;

        var normalized = NormalizeLanguage(language);

        if (Translations.TryGetValue(normalized, out var exact) && exact.TryGetValue(key, out var text))
        {
            return text;
        }

        var primary = PrimarySubtag(normalized);
        if (primary != normalized &&
            Translations.TryGetValue(primary, out var basic) &&
            basic.TryGetValue(key, out var basicText))
        {
            return basicText;
        }

        return Translations[DefaultLanguage].TryGetValue(key, out var fallback) ? fallback : key;
    }

    private static string NormalizeLanguage(string? language) =>
        string.IsNullOrWhiteSpace(language)
            ? DefaultLanguage
            : language.Trim().Replace('_', '-').ToLowerInvariant();

    private static string PrimarySubtag(string language)
    {
        var separator = language.IndexOf('-', StringComparison.Ordinal);
        return separator < 0 ? language : language[..separator];
    }

    private static FrozenDictionary<string, FrozenDictionary<string, string>> BuildTranslations()
    {
        var english = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IdentityMessageKeys.FullNameRequired] = "Your full name is required.",
            [IdentityMessageKeys.FullNameLength] = "Your full name must be between 2 and 120 characters.",
            [IdentityMessageKeys.PhoneRequired] = "A phone number is required.",
            [IdentityMessageKeys.EmailRequired] = "An email address is required.",
            [IdentityMessageKeys.PhoneFormat] = "Enter a valid international phone number, for example +2348012345678.",
            [IdentityMessageKeys.PasswordRequired] = "A password is required.",
            [IdentityMessageKeys.PasswordTooShort] = "Your password must be at least {0} characters long.",
            [IdentityMessageKeys.PasswordTooLong] = "Your password must be no more than {0} characters long.",
            [IdentityMessageKeys.PasswordNeedsUppercase] = "Your password must contain an uppercase letter.",
            [IdentityMessageKeys.PasswordNeedsLowercase] = "Your password must contain a lowercase letter.",
            [IdentityMessageKeys.PasswordNeedsDigit] = "Your password must contain a digit.",
            [IdentityMessageKeys.PasswordNeedsSymbol] = "Your password must contain a symbol.",
            [IdentityMessageKeys.PasswordContainsPersonalInfo] = "Your password must not contain your name or phone number.",
            [IdentityMessageKeys.PasswordCommon] = "This password is too common. Choose something harder to guess.",
            [IdentityMessageKeys.NationalityRequired] = "Your nationality is required.",
            [IdentityMessageKeys.NationalityFormat] = "Nationality must be a two-letter country code, for example NG.",
            [IdentityMessageKeys.CountryOfResidenceRequired] = "Your country of residence is required.",
            [IdentityMessageKeys.CountryOfResidenceFormat] = "Country of residence must be a two-letter country code, for example CA.",
            [IdentityMessageKeys.LanguageFormat] = "Enter a valid language tag, for example en or pt-BR.",
            [IdentityMessageKeys.TimeZoneFormat] = "Enter a valid time zone, for example Africa/Lagos.",
            [IdentityMessageKeys.ReferralCodeFormat] = "A referral code has only letters and numbers.",
            [IdentityMessageKeys.EmailFormat] = "Enter a valid email address.",
            [IdentityMessageKeys.OtpRequired] = "A verification code is required.",
            [IdentityMessageKeys.OtpFormat] = "The verification code must be {0} digits.",
            [IdentityMessageKeys.OtpPurposeUnknown] = "That verification purpose is not recognised.",
            [IdentityMessageKeys.StepUpScopeUnknown] = "That is not something we ask you to confirm.",
            [IdentityMessageKeys.OtpToConfirmPhone] = "to confirm this number",
            [IdentityMessageKeys.OtpToResetPassword] = "to set a new password",
            [IdentityMessageKeys.OtpToRecoverAccount] = "to unlock your account",
            [IdentityMessageKeys.OtpToWithdraw] = "to withdraw money",
            [IdentityMessageKeys.OtpToSignIn] = "to sign in",
            [IdentityMessageKeys.OtpToChangePhone] = "to use this number for your account",
            [IdentityMessageKeys.OtpToChangePayout] = "to change where your money is paid out",
            [IdentityMessageKeys.OtpSmsBody] =
                "Your Diaspora code {2} is {0}. It expires in {1} minutes. Never share it with anyone.",
            [IdentityMessageKeys.OtpEmailSubject] = "Your Diaspora verification code",
            [IdentityMessageKeys.OtpEmailBody] =
                "Your Diaspora code {2} is {0}. It expires in {1} minutes. Never share it "
                + "with anyone.\n\nIf you did not request this code, you can ignore "
                + "this message. Your password has not been changed.",
            [IdentityMessageKeys.OtpEmailFooter] =
                "If you did not ask to reset your password, no action is needed and your password has not changed.",
            [IdentityMessageKeys.EmailVerificationSubject] = "Confirm your email address for Diaspora",
            [IdentityMessageKeys.EmailVerificationBody] = "Tap the button below to confirm this is your email address. The link works for {0} hours.",
            [IdentityMessageKeys.EmailVerificationButton] = "Confirm my email",
            [IdentityMessageKeys.EmailVerificationFooter] = "You are receiving this because this address was added to a Diaspora account. If that was not you, ignore this email and nothing will change.",
            [IdentityMessageKeys.EmailChangeSubject] = "Confirm your new email address for Diaspora",
            [IdentityMessageKeys.EmailChangeBody] = "Tap the button below to make this the email address you sign in to Diaspora with. Until you do, nothing changes. The link works for {0} hours.",
            [IdentityMessageKeys.EmailChangeButton] = "Confirm my new email",
            [IdentityMessageKeys.EmailChangeFooter] = "You are receiving this because someone asked to move a Diaspora account to this address. If that was not you, ignore this email and nothing will change.",
            [IdentityMessageKeys.EmailChangeUnavailableSubject] = "Someone tried to use this email address on Diaspora",
            [IdentityMessageKeys.EmailChangeUnavailableBody] = "Someone signed in to a Diaspora account asked to change its email address to this one. This address already belongs to a Diaspora account, so nothing was changed. If that was you, sign in with this address instead. If it was not, you do not need to do anything.",
            [IdentityMessageKeys.EmailChangeRequestedSubject] = "A change to your Diaspora email address was requested",
            [IdentityMessageKeys.EmailChangeRequestedBody] = "Someone signed in to your Diaspora account asked to change its email address to {0}. Nothing changes unless that address confirms within {1} hours, and until then this address is still the one you sign in with.\n\nIf this was not you, change or reset your password now. That cancels the change and signs out every other device.",
            [IdentityMessageKeys.EmailChangeCompletedSubject] = "Your Diaspora email address was changed",
            [IdentityMessageKeys.EmailChangeCompletedBody] = "The email address you sign in to Diaspora with is now {0}, and every other device was signed out. This address will no longer receive account emails.\n\nIf this was not you, contact Diaspora support straight away.",
            [IdentityMessageKeys.PhoneChangeRequestedSubject] = "A change to your Diaspora phone number was requested",
            [IdentityMessageKeys.PhoneChangeRequestedBody] = "Someone signed in to your Diaspora account asked to change its phone number to {0}. Nothing changes unless that number is confirmed within {1} minutes, and until then the number on your account stays as it is.\n\nIf this was not you, change or reset your password now. That signs out every other device, which stops the change.",
            [IdentityMessageKeys.PhoneChangeCompletedSubject] = "Your Diaspora phone number was changed",
            [IdentityMessageKeys.PhoneChangeCompletedBody] = "The phone number on your Diaspora account is now {0}, and every other device was signed out. The codes we text you will go to this number from now on.\n\nIf this was not you, contact Diaspora support straight away.",
            [IdentityMessageKeys.AccountDeletionRequestedSubject] = "Your Diaspora account will be deleted",
            [IdentityMessageKeys.AccountDeletionRequestedBody] = "You asked for your Diaspora account to be deleted. It is now hidden, every device has been signed out, and it will be deleted on {0}.\n\nIf you change your mind, sign in before then and your account will stay. If this was not you, sign in now and change your password.",
            [IdentityMessageKeys.AccountDeletionCancelledSubject] = "Your Diaspora account will not be deleted",
            [IdentityMessageKeys.AccountDeletionCancelledBody] = "You signed in to your Diaspora account, so the deletion you asked for is cancelled and your account can be seen again.\n\nIf you still want to delete it, ask again in Settings. If this was not you, change your password now.",
            [IdentityMessageKeys.AccountDeletionPostponedSubject] = "We could not delete your Diaspora account yet",
            [IdentityMessageKeys.AccountDeletionPostponedBody] = "Your Diaspora account was due to be deleted, but some things have to be settled first:\n\n{0}\n\nYour account stays hidden, and we will try again on {1}. To settle them, sign in, which cancels the deletion, and ask again once they are done.",
            [IdentityMessageKeys.AccountDeletionCompletedSubject] = "Your Diaspora account has been deleted",
            [IdentityMessageKeys.AccountDeletionCompletedBody] = "Your Diaspora account has been deleted, as you asked. Your name, phone number, email address and photo have been removed from it, and it cannot be signed in to again.\n\nThis is the last email we will send to this address.",
            [IdentityMessageKeys.RefreshTokenRequired] = "A refresh token is required.",
            [IdentityMessageKeys.CurrentPasswordRequired] = "Your current password is required.",
            [IdentityMessageKeys.DeviceIdentifierRequired] = "A device identifier is required.",
            [IdentityMessageKeys.DeviceIdentifierLength] = "The device identifier is too long.",
            [IdentityMessageKeys.PlatformUnknown] = "That platform is not recognised.",
            [IdentityMessageKeys.PushTokenLength] = "The push token is too long.",
            [IdentityMessageKeys.ReasonRequired] = "A reason is required.",
            [IdentityMessageKeys.ReasonLength] = "The reason is too long.",
            [IdentityMessageKeys.TrustOutcomeUnknown] = "That trust decision outcome is not recognised.",
            [IdentityMessageKeys.UserIdRequired] = "A user identifier is required.",
            [IdentityMessageKeys.NotesLength] = "The notes are too long.",
            [IdentityMessageKeys.ReasonCodeRequired] = "Choose a reason from the list.",
            [IdentityMessageKeys.ReasonCodeUnknown] = "That reason is not one on the list.",
            [IdentityMessageKeys.ReasonTooShort] = "Write at least 10 characters about why.",
            [IdentityMessageKeys.NoteRequired] = "A note is required."
        };

        var french = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IdentityMessageKeys.FullNameRequired] = "Votre nom complet est requis.",
            [IdentityMessageKeys.FullNameLength] = "Votre nom complet doit contenir entre 2 et 120 caractères.",
            [IdentityMessageKeys.PhoneRequired] = "Un numéro de téléphone est requis.",
            [IdentityMessageKeys.EmailRequired] = "Une adresse e-mail est requise.",
            [IdentityMessageKeys.PhoneFormat] = "Saisissez un numéro international valide, par exemple +2348012345678.",
            [IdentityMessageKeys.PasswordRequired] = "Un mot de passe est requis.",
            [IdentityMessageKeys.PasswordTooShort] = "Votre mot de passe doit contenir au moins {0} caractères.",
            [IdentityMessageKeys.PasswordTooLong] = "Votre mot de passe ne doit pas dépasser {0} caractères.",
            [IdentityMessageKeys.PasswordNeedsUppercase] = "Votre mot de passe doit contenir une majuscule.",
            [IdentityMessageKeys.PasswordNeedsLowercase] = "Votre mot de passe doit contenir une minuscule.",
            [IdentityMessageKeys.PasswordNeedsDigit] = "Votre mot de passe doit contenir un chiffre.",
            [IdentityMessageKeys.PasswordNeedsSymbol] = "Votre mot de passe doit contenir un symbole.",
            [IdentityMessageKeys.PasswordContainsPersonalInfo] = "Votre mot de passe ne doit pas contenir votre nom ni votre numéro de téléphone.",
            [IdentityMessageKeys.PasswordCommon] = "Ce mot de passe est trop courant. Choisissez-en un plus difficile à deviner.",
            [IdentityMessageKeys.NationalityRequired] = "Votre nationalité est requise.",
            [IdentityMessageKeys.NationalityFormat] = "La nationalité doit être un code pays à deux lettres, par exemple NG.",
            [IdentityMessageKeys.CountryOfResidenceRequired] = "Votre pays de résidence est requis.",
            [IdentityMessageKeys.CountryOfResidenceFormat] = "Le pays de résidence doit être un code pays à deux lettres, par exemple CA.",
            [IdentityMessageKeys.LanguageFormat] = "Saisissez une étiquette de langue valide, par exemple fr ou pt-BR.",
            [IdentityMessageKeys.TimeZoneFormat] = "Saisissez un fuseau horaire valide, par exemple Africa/Lagos.",
            [IdentityMessageKeys.ReferralCodeFormat] = "Un code de parrainage ne contient que des lettres et des chiffres.",
            [IdentityMessageKeys.EmailFormat] = "Saisissez une adresse e-mail valide.",
            [IdentityMessageKeys.OtpRequired] = "Un code de vérification est requis.",
            [IdentityMessageKeys.OtpFormat] = "Le code de vérification doit comporter {0} chiffres.",
            [IdentityMessageKeys.OtpPurposeUnknown] = "Ce type de vérification n'est pas reconnu.",
            [IdentityMessageKeys.StepUpScopeUnknown] = "Ce n'est pas une opération que nous vous demandons de confirmer.",
            [IdentityMessageKeys.OtpToConfirmPhone] = "pour confirmer ce numéro",
            [IdentityMessageKeys.OtpToResetPassword] = "pour choisir un nouveau mot de passe",
            [IdentityMessageKeys.OtpToRecoverAccount] = "pour débloquer votre compte",
            [IdentityMessageKeys.OtpToWithdraw] = "pour retirer de l'argent",
            [IdentityMessageKeys.OtpToSignIn] = "pour vous connecter",
            [IdentityMessageKeys.OtpToChangePhone] = "pour utiliser ce numéro avec votre compte",
            [IdentityMessageKeys.OtpToChangePayout] = "pour modifier où votre argent est versé",
            [IdentityMessageKeys.OtpSmsBody] =
                "Votre code Diaspora {2} est {0}. Il expire dans {1} minutes. Ne le partagez avec personne.",
            [IdentityMessageKeys.OtpEmailSubject] = "Votre code de vérification Diaspora",
            [IdentityMessageKeys.OtpEmailBody] =
                "Votre code Diaspora {2} est {0}. Il expire dans {1} minutes. Ne le partagez "
                + "avec personne.\n\nSi vous n'avez pas demandé ce code, vous "
                + "pouvez ignorer ce message. Votre mot de passe n'a pas été modifié.",
            [IdentityMessageKeys.OtpEmailFooter] =
                "Si vous n'avez pas demandé à réinitialiser votre mot de passe, aucune action "
                + "n'est nécessaire et votre mot de passe reste inchangé.",
            [IdentityMessageKeys.EmailVerificationSubject] = "Confirmez votre adresse e-mail pour Diaspora",
            [IdentityMessageKeys.EmailVerificationBody] = "Appuyez sur le bouton ci-dessous pour confirmer que cette adresse e-mail est bien la vôtre. Le lien est valable {0} heures.",
            [IdentityMessageKeys.EmailVerificationButton] = "Confirmer mon e-mail",
            [IdentityMessageKeys.EmailVerificationFooter] = "Vous recevez ce message parce que cette adresse a été ajoutée à un compte Diaspora. Si ce n'était pas vous, ignorez cet e-mail : rien ne changera.",
            [IdentityMessageKeys.EmailChangeSubject] = "Confirmez votre nouvelle adresse e-mail pour Diaspora",
            [IdentityMessageKeys.EmailChangeBody] = "Appuyez sur le bouton ci-dessous pour utiliser cette adresse pour vous connecter à Diaspora. Tant que vous ne l'avez pas fait, rien ne change. Le lien est valable {0} heures.",
            [IdentityMessageKeys.EmailChangeButton] = "Confirmer ma nouvelle adresse",
            [IdentityMessageKeys.EmailChangeFooter] = "Vous recevez ce message parce que quelqu'un a demandé à associer un compte Diaspora à cette adresse. Si ce n'était pas vous, ignorez cet e-mail : rien ne changera.",
            [IdentityMessageKeys.EmailChangeUnavailableSubject] = "Quelqu'un a essayé d'utiliser cette adresse e-mail sur Diaspora",
            [IdentityMessageKeys.EmailChangeUnavailableBody] = "Une personne connectée à un compte Diaspora a demandé à remplacer son adresse e-mail par celle-ci. Cette adresse appartient déjà à un compte Diaspora, donc rien n'a été modifié. Si c'était vous, connectez-vous plutôt avec cette adresse. Sinon, vous n'avez rien à faire.",
            [IdentityMessageKeys.EmailChangeRequestedSubject] = "Une modification de votre adresse e-mail Diaspora a été demandée",
            [IdentityMessageKeys.EmailChangeRequestedBody] = "Une personne connectée à votre compte Diaspora a demandé à remplacer son adresse e-mail par {0}. Rien ne change tant que cette adresse n'a pas confirmé, dans un délai de {1} heures ; d'ici là, vous vous connectez toujours avec cette adresse-ci.\n\nSi ce n'était pas vous, changez ou réinitialisez votre mot de passe maintenant. Cela annule la modification et déconnecte tous les autres appareils.",
            [IdentityMessageKeys.EmailChangeCompletedSubject] = "Votre adresse e-mail Diaspora a été modifiée",
            [IdentityMessageKeys.EmailChangeCompletedBody] = "L'adresse e-mail avec laquelle vous vous connectez à Diaspora est désormais {0}, et tous les autres appareils ont été déconnectés. Cette adresse ne recevra plus les e-mails du compte.\n\nSi ce n'était pas vous, contactez immédiatement l'assistance Diaspora.",
            [IdentityMessageKeys.PhoneChangeRequestedSubject] = "Une modification de votre numéro de téléphone Diaspora a été demandée",
            [IdentityMessageKeys.PhoneChangeRequestedBody] = "Une personne connectée à votre compte Diaspora a demandé à remplacer son numéro de téléphone par {0}. Rien ne change tant que ce numéro n'a pas été confirmé, dans un délai de {1} minutes ; d'ici là, le numéro de votre compte reste le même.\n\nSi ce n'était pas vous, changez ou réinitialisez votre mot de passe maintenant. Cela déconnecte tous les autres appareils, ce qui arrête la modification.",
            [IdentityMessageKeys.PhoneChangeCompletedSubject] = "Votre numéro de téléphone Diaspora a été modifié",
            [IdentityMessageKeys.PhoneChangeCompletedBody] = "Le numéro de téléphone de votre compte Diaspora est désormais {0}, et tous les autres appareils ont été déconnectés. Les codes que nous vous envoyons par SMS arriveront désormais sur ce numéro.\n\nSi ce n'était pas vous, contactez immédiatement l'assistance Diaspora.",
            [IdentityMessageKeys.AccountDeletionRequestedSubject] = "Votre compte Diaspora va être supprimé",
            [IdentityMessageKeys.AccountDeletionRequestedBody] = "Vous avez demandé la suppression de votre compte Diaspora. Il est désormais masqué, tous les appareils ont été déconnectés, et il sera supprimé le {0}.\n\nSi vous changez d'avis, connectez-vous avant cette date et votre compte sera conservé. Si ce n'était pas vous, connectez-vous maintenant et changez votre mot de passe.",
            [IdentityMessageKeys.AccountDeletionCancelledSubject] = "Votre compte Diaspora ne sera pas supprimé",
            [IdentityMessageKeys.AccountDeletionCancelledBody] = "Vous vous êtes connecté à votre compte Diaspora : la suppression que vous aviez demandée est annulée et votre compte est de nouveau visible.\n\nSi vous souhaitez toujours le supprimer, refaites la demande dans les paramètres. Si ce n'était pas vous, changez votre mot de passe maintenant.",
            [IdentityMessageKeys.AccountDeletionPostponedSubject] = "Nous n'avons pas encore pu supprimer votre compte Diaspora",
            [IdentityMessageKeys.AccountDeletionPostponedBody] = "Votre compte Diaspora devait être supprimé, mais certains points doivent d'abord être réglés :\n\n{0}\n\nVotre compte reste masqué, et nous réessaierons le {1}. Pour les régler, connectez-vous, ce qui annule la suppression, puis refaites la demande une fois que c'est fait.",
            [IdentityMessageKeys.AccountDeletionCompletedSubject] = "Votre compte Diaspora a été supprimé",
            [IdentityMessageKeys.AccountDeletionCompletedBody] = "Votre compte Diaspora a été supprimé, comme vous l'avez demandé. Votre nom, votre numéro de téléphone, votre adresse e-mail et votre photo en ont été retirés, et il n'est plus possible de s'y connecter.\n\nCeci est le dernier e-mail que nous enverrons à cette adresse.",
            [IdentityMessageKeys.RefreshTokenRequired] = "Un jeton de rafraîchissement est requis.",
            [IdentityMessageKeys.CurrentPasswordRequired] = "Votre mot de passe actuel est requis.",
            [IdentityMessageKeys.DeviceIdentifierRequired] = "Un identifiant d'appareil est requis.",
            [IdentityMessageKeys.DeviceIdentifierLength] = "L'identifiant d'appareil est trop long.",
            [IdentityMessageKeys.PlatformUnknown] = "Cette plateforme n'est pas reconnue.",
            [IdentityMessageKeys.PushTokenLength] = "Le jeton de notification est trop long.",
            [IdentityMessageKeys.ReasonRequired] = "Un motif est requis.",
            [IdentityMessageKeys.ReasonLength] = "Le motif est trop long.",
            [IdentityMessageKeys.TrustOutcomeUnknown] = "Ce résultat de décision de confiance n'est pas reconnu.",
            [IdentityMessageKeys.UserIdRequired] = "Un identifiant d'utilisateur est requis.",
            [IdentityMessageKeys.NotesLength] = "Les notes sont trop longues.",
            [IdentityMessageKeys.ReasonCodeRequired] = "Choisissez un motif dans la liste.",
            [IdentityMessageKeys.ReasonCodeUnknown] = "Ce motif ne figure pas dans la liste.",
            [IdentityMessageKeys.ReasonTooShort] = "Expliquez pourquoi en au moins 10 caractères.",
            [IdentityMessageKeys.NoteRequired] = "Une note est requise."
        };

        var portuguese = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IdentityMessageKeys.FullNameRequired] = "O seu nome completo é obrigatório.",
            [IdentityMessageKeys.FullNameLength] = "O seu nome completo deve ter entre 2 e 120 caracteres.",
            [IdentityMessageKeys.PhoneRequired] = "É necessário um número de telefone.",
            [IdentityMessageKeys.EmailRequired] = "É necessário um endereço de e-mail.",
            [IdentityMessageKeys.PhoneFormat] = "Introduza um número internacional válido, por exemplo +2348012345678.",
            [IdentityMessageKeys.PasswordRequired] = "É necessária uma palavra-passe.",
            [IdentityMessageKeys.PasswordTooShort] = "A sua palavra-passe deve ter pelo menos {0} caracteres.",
            [IdentityMessageKeys.PasswordTooLong] = "A sua palavra-passe não deve exceder {0} caracteres.",
            [IdentityMessageKeys.PasswordNeedsUppercase] = "A sua palavra-passe deve conter uma letra maiúscula.",
            [IdentityMessageKeys.PasswordNeedsLowercase] = "A sua palavra-passe deve conter uma letra minúscula.",
            [IdentityMessageKeys.PasswordNeedsDigit] = "A sua palavra-passe deve conter um dígito.",
            [IdentityMessageKeys.PasswordNeedsSymbol] = "A sua palavra-passe deve conter um símbolo.",
            [IdentityMessageKeys.PasswordContainsPersonalInfo] = "A sua palavra-passe não deve conter o seu nome nem o seu número de telefone.",
            [IdentityMessageKeys.PasswordCommon] = "Esta palavra-passe é demasiado comum. Escolha uma mais difícil de adivinhar.",
            [IdentityMessageKeys.NationalityRequired] = "A sua nacionalidade é obrigatória.",
            [IdentityMessageKeys.NationalityFormat] = "A nacionalidade deve ser um código de país de duas letras, por exemplo NG.",
            [IdentityMessageKeys.CountryOfResidenceRequired] = "O seu país de residência é obrigatório.",
            [IdentityMessageKeys.CountryOfResidenceFormat] = "O país de residência deve ser um código de país de duas letras, por exemplo CA.",
            [IdentityMessageKeys.LanguageFormat] = "Introduza uma etiqueta de idioma válida, por exemplo pt ou pt-BR.",
            [IdentityMessageKeys.TimeZoneFormat] = "Introduza um fuso horário válido, por exemplo Africa/Lagos.",
            [IdentityMessageKeys.ReferralCodeFormat] = "Um código de convite tem apenas letras e números.",
            [IdentityMessageKeys.EmailFormat] = "Introduza um endereço de e-mail válido.",
            [IdentityMessageKeys.OtpRequired] = "É necessário um código de verificação.",
            [IdentityMessageKeys.OtpFormat] = "O código de verificação deve ter {0} dígitos.",
            [IdentityMessageKeys.OtpPurposeUnknown] = "Esse tipo de verificação não é reconhecido.",
            [IdentityMessageKeys.StepUpScopeUnknown] = "Isso não é algo que pedimos para você confirmar.",
            [IdentityMessageKeys.OtpToConfirmPhone] = "para confirmar este número",
            [IdentityMessageKeys.OtpToResetPassword] = "para definir uma nova palavra-passe",
            [IdentityMessageKeys.OtpToRecoverAccount] = "para desbloquear a sua conta",
            [IdentityMessageKeys.OtpToWithdraw] = "para levantar dinheiro",
            [IdentityMessageKeys.OtpToSignIn] = "para iniciar sessão",
            [IdentityMessageKeys.OtpToChangePhone] = "para usar este número na sua conta",
            [IdentityMessageKeys.OtpToChangePayout] = "para alterar a conta que recebe o seu dinheiro",
            [IdentityMessageKeys.OtpSmsBody] =
                "O seu código Diaspora {2} é {0}. Expira em {1} minutos. Nunca o partilhe com ninguém.",
            [IdentityMessageKeys.OtpEmailSubject] = "O seu código de verificação Diaspora",
            [IdentityMessageKeys.OtpEmailBody] =
                "O seu código Diaspora {2} é {0}. Expira em {1} minutos. Nunca o partilhe "
                + "com ninguém.\n\nSe não solicitou este código, pode ignorar esta "
                + "mensagem. A sua palavra-passe não foi alterada.",
            [IdentityMessageKeys.OtpEmailFooter] =
                "Se não pediu para redefinir a sua palavra-passe, não é necessária qualquer "
                + "ação e a sua palavra-passe permanece inalterada.",
            [IdentityMessageKeys.EmailVerificationSubject] = "Confirme o seu endereço de email para a Diaspora",
            [IdentityMessageKeys.EmailVerificationBody] = "Toque no botão abaixo para confirmar que este é o seu endereço de email. A ligação é válida durante {0} horas.",
            [IdentityMessageKeys.EmailVerificationButton] = "Confirmar o meu email",
            [IdentityMessageKeys.EmailVerificationFooter] = "Está a receber esta mensagem porque este endereço foi adicionado a uma conta Diaspora. Se não foi você, ignore este email e nada será alterado.",
            [IdentityMessageKeys.EmailChangeSubject] = "Confirme o seu novo endereço de email para a Diaspora",
            [IdentityMessageKeys.EmailChangeBody] = "Toque no botão abaixo para passar a iniciar sessão na Diaspora com este endereço de email. Até o fazer, nada muda. A ligação é válida durante {0} horas.",
            [IdentityMessageKeys.EmailChangeButton] = "Confirmar o meu novo email",
            [IdentityMessageKeys.EmailChangeFooter] = "Está a receber esta mensagem porque alguém pediu para associar uma conta Diaspora a este endereço. Se não foi você, ignore este email e nada será alterado.",
            [IdentityMessageKeys.EmailChangeUnavailableSubject] = "Alguém tentou usar este endereço de email na Diaspora",
            [IdentityMessageKeys.EmailChangeUnavailableBody] = "Alguém com sessão iniciada numa conta Diaspora pediu para mudar o endereço de email dessa conta para este. Este endereço já pertence a uma conta Diaspora, por isso nada foi alterado. Se foi você, inicie sessão com este endereço. Se não foi, não precisa de fazer nada.",
            [IdentityMessageKeys.EmailChangeRequestedSubject] = "Foi pedida uma alteração ao seu endereço de email da Diaspora",
            [IdentityMessageKeys.EmailChangeRequestedBody] = "Alguém com sessão iniciada na sua conta Diaspora pediu para mudar o endereço de email para {0}. Nada muda a menos que esse endereço confirme no prazo de {1} horas e, até lá, continua a iniciar sessão com este endereço.\n\nSe não foi você, altere ou reponha a sua palavra-passe agora. Isso cancela a alteração e termina a sessão em todos os outros dispositivos.",
            [IdentityMessageKeys.EmailChangeCompletedSubject] = "O seu endereço de email da Diaspora foi alterado",
            [IdentityMessageKeys.EmailChangeCompletedBody] = "O endereço de email com que inicia sessão na Diaspora é agora {0}, e a sessão foi terminada em todos os outros dispositivos. Este endereço deixará de receber emails da conta.\n\nSe não foi você, contacte de imediato o apoio da Diaspora.",
            [IdentityMessageKeys.PhoneChangeRequestedSubject] = "Foi pedida uma alteração ao seu número de telefone da Diaspora",
            [IdentityMessageKeys.PhoneChangeRequestedBody] = "Alguém com sessão iniciada na sua conta Diaspora pediu para mudar o número de telefone para {0}. Nada muda a menos que esse número seja confirmado no prazo de {1} minutos e, até lá, o número da sua conta continua o mesmo.\n\nSe não foi você, altere ou reponha a sua palavra-passe agora. Isso termina a sessão em todos os outros dispositivos, o que interrompe a alteração.",
            [IdentityMessageKeys.PhoneChangeCompletedSubject] = "O seu número de telefone da Diaspora foi alterado",
            [IdentityMessageKeys.PhoneChangeCompletedBody] = "O número de telefone da sua conta Diaspora é agora {0}, e a sessão foi terminada em todos os outros dispositivos. A partir de agora, os códigos que lhe enviamos por SMS chegarão a este número.\n\nSe não foi você, contacte de imediato o apoio da Diaspora.",
            [IdentityMessageKeys.AccountDeletionRequestedSubject] = "A sua conta Diaspora vai ser eliminada",
            [IdentityMessageKeys.AccountDeletionRequestedBody] = "Pediu para eliminar a sua conta Diaspora. A conta está agora oculta, a sessão foi terminada em todos os dispositivos e será eliminada a {0}.\n\nSe mudar de ideias, inicie sessão antes dessa data e a sua conta será mantida. Se não foi você, inicie sessão agora e altere a sua palavra-passe.",
            [IdentityMessageKeys.AccountDeletionCancelledSubject] = "A sua conta Diaspora não vai ser eliminada",
            [IdentityMessageKeys.AccountDeletionCancelledBody] = "Iniciou sessão na sua conta Diaspora, por isso a eliminação que pediu foi cancelada e a sua conta voltou a estar visível.\n\nSe ainda a quiser eliminar, faça um novo pedido nas definições. Se não foi você, altere a sua palavra-passe agora.",
            [IdentityMessageKeys.AccountDeletionPostponedSubject] = "Ainda não foi possível eliminar a sua conta Diaspora",
            [IdentityMessageKeys.AccountDeletionPostponedBody] = "A sua conta Diaspora devia ser eliminada, mas há assuntos a resolver primeiro:\n\n{0}\n\nA sua conta continua oculta e voltaremos a tentar a {1}. Para os resolver, inicie sessão, o que cancela a eliminação, e faça um novo pedido quando estiverem resolvidos.",
            [IdentityMessageKeys.AccountDeletionCompletedSubject] = "A sua conta Diaspora foi eliminada",
            [IdentityMessageKeys.AccountDeletionCompletedBody] = "A sua conta Diaspora foi eliminada, como pediu. O seu nome, número de telefone, endereço de email e fotografia foram removidos e já não é possível iniciar sessão nela.\n\nEste é o último email que enviaremos para este endereço.",
            [IdentityMessageKeys.RefreshTokenRequired] = "É necessário um token de atualização.",
            [IdentityMessageKeys.CurrentPasswordRequired] = "A sua palavra-passe atual é obrigatória.",
            [IdentityMessageKeys.DeviceIdentifierRequired] = "É necessário um identificador de dispositivo.",
            [IdentityMessageKeys.DeviceIdentifierLength] = "O identificador do dispositivo é demasiado longo.",
            [IdentityMessageKeys.PlatformUnknown] = "Essa plataforma não é reconhecida.",
            [IdentityMessageKeys.PushTokenLength] = "O token de notificação é demasiado longo.",
            [IdentityMessageKeys.ReasonRequired] = "É necessário um motivo.",
            [IdentityMessageKeys.ReasonLength] = "O motivo é demasiado longo.",
            [IdentityMessageKeys.TrustOutcomeUnknown] = "Esse resultado de decisão de confiança não é reconhecido.",
            [IdentityMessageKeys.UserIdRequired] = "É necessário um identificador de utilizador.",
            [IdentityMessageKeys.NotesLength] = "As notas são demasiado longas.",
            [IdentityMessageKeys.ReasonCodeRequired] = "Escolha um motivo da lista.",
            [IdentityMessageKeys.ReasonCodeUnknown] = "Esse motivo não consta da lista.",
            [IdentityMessageKeys.ReasonTooShort] = "Explique o porquê em pelo menos 10 caracteres.",
            [IdentityMessageKeys.NoteRequired] = "É necessária uma nota."
        };

        var arabic = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IdentityMessageKeys.FullNameRequired] = "الاسم الكامل مطلوب.",
            [IdentityMessageKeys.FullNameLength] = "يجب أن يتراوح الاسم الكامل بين 2 و120 حرفًا.",
            [IdentityMessageKeys.PhoneRequired] = "رقم الهاتف مطلوب.",
            [IdentityMessageKeys.EmailRequired] = "عنوان البريد الإلكتروني مطلوب.",
            [IdentityMessageKeys.PhoneFormat] = "أدخل رقم هاتف دولي صحيح، مثل ‎+2348012345678.",
            [IdentityMessageKeys.PasswordRequired] = "كلمة المرور مطلوبة.",
            [IdentityMessageKeys.PasswordTooShort] = "يجب ألا تقل كلمة المرور عن {0} أحرف.",
            [IdentityMessageKeys.PasswordTooLong] = "يجب ألا تزيد كلمة المرور عن {0} حرفًا.",
            [IdentityMessageKeys.PasswordNeedsUppercase] = "يجب أن تحتوي كلمة المرور على حرف كبير.",
            [IdentityMessageKeys.PasswordNeedsLowercase] = "يجب أن تحتوي كلمة المرور على حرف صغير.",
            [IdentityMessageKeys.PasswordNeedsDigit] = "يجب أن تحتوي كلمة المرور على رقم.",
            [IdentityMessageKeys.PasswordNeedsSymbol] = "يجب أن تحتوي كلمة المرور على رمز.",
            [IdentityMessageKeys.PasswordContainsPersonalInfo] = "يجب ألا تحتوي كلمة المرور على اسمك أو رقم هاتفك.",
            [IdentityMessageKeys.PasswordCommon] = "كلمة المرور هذه شائعة جدًا. اختر كلمة يصعب تخمينها.",
            [IdentityMessageKeys.NationalityRequired] = "الجنسية مطلوبة.",
            [IdentityMessageKeys.NationalityFormat] = "يجب أن تكون الجنسية رمز دولة من حرفين، مثل NG.",
            [IdentityMessageKeys.CountryOfResidenceRequired] = "بلد الإقامة مطلوب.",
            [IdentityMessageKeys.CountryOfResidenceFormat] = "يجب أن يكون بلد الإقامة رمز دولة من حرفين، مثل CA.",
            [IdentityMessageKeys.LanguageFormat] = "أدخل رمز لغة صحيحًا، مثل ar أو pt-BR.",
            [IdentityMessageKeys.TimeZoneFormat] = "أدخل منطقة زمنية صحيحة، مثل Africa/Lagos.",
            [IdentityMessageKeys.ReferralCodeFormat] = "يتكون رمز الإحالة من أحرف وأرقام فقط.",
            [IdentityMessageKeys.EmailFormat] = "أدخل عنوان بريد إلكتروني صحيحًا.",
            [IdentityMessageKeys.OtpRequired] = "رمز التحقق مطلوب.",
            [IdentityMessageKeys.OtpFormat] = "يجب أن يتكون رمز التحقق من {0} أرقام.",
            [IdentityMessageKeys.OtpPurposeUnknown] = "غرض التحقق هذا غير معروف.",
            [IdentityMessageKeys.StepUpScopeUnknown] = "هذا ليس إجراءً نطلب منك تأكيده.",
            [IdentityMessageKeys.OtpToConfirmPhone] = "لتأكيد هذا الرقم",
            [IdentityMessageKeys.OtpToResetPassword] = "لتعيين كلمة مرور جديدة",
            [IdentityMessageKeys.OtpToRecoverAccount] = "لإلغاء قفل حسابك",
            [IdentityMessageKeys.OtpToWithdraw] = "لسحب المال",
            [IdentityMessageKeys.OtpToSignIn] = "لتسجيل الدخول",
            [IdentityMessageKeys.OtpToChangePhone] = "لاستخدام هذا الرقم في حسابك",
            [IdentityMessageKeys.OtpToChangePayout] = "لتغيير الحساب الذي يستلم أموالك",
            [IdentityMessageKeys.OtpSmsBody] =
                "رمز Diaspora {2} هو {0}. تنتهي صلاحيته خلال {1} دقيقة. لا تشاركه مع أحد.",
            [IdentityMessageKeys.OtpEmailSubject] = "رمز التحقق الخاص بك في Diaspora",
            [IdentityMessageKeys.OtpEmailBody] =
                "رمز Diaspora {2} هو {0}. تنتهي صلاحيته خلال {1} دقيقة. لا تشاركه مع أحد.\n\n"
                + "إذا لم تطلب هذا الرمز، يمكنك تجاهل هذه الرسالة. لم يتم تغيير كلمة المرور الخاصة بك.",
            [IdentityMessageKeys.OtpEmailFooter] =
                "إذا لم تطلب إعادة تعيين كلمة المرور، فلا حاجة لأي إجراء ولم تتغير كلمة المرور الخاصة بك.",
            [IdentityMessageKeys.EmailVerificationSubject] = "أكّد عنوان بريدك الإلكتروني في Diaspora",
            [IdentityMessageKeys.EmailVerificationBody] = "اضغط على الزر أدناه لتأكيد أن هذا هو عنوان بريدك الإلكتروني. يبقى الرابط صالحًا لمدة {0} ساعة.",
            [IdentityMessageKeys.EmailVerificationButton] = "تأكيد بريدي الإلكتروني",
            [IdentityMessageKeys.EmailVerificationFooter] = "وصلتك هذه الرسالة لأن هذا العنوان أُضيف إلى حساب في Diaspora. إذا لم تكن أنت، فتجاهل هذه الرسالة ولن يتغير شيء.",
            [IdentityMessageKeys.EmailChangeSubject] = "أكّد عنوان بريدك الإلكتروني الجديد في Diaspora",
            [IdentityMessageKeys.EmailChangeBody] = "اضغط على الزر أدناه لتسجّل الدخول إلى Diaspora بهذا العنوان. لن يتغير شيء حتى تفعل ذلك. يبقى الرابط صالحًا لمدة {0} ساعة.",
            [IdentityMessageKeys.EmailChangeButton] = "تأكيد بريدي الجديد",
            [IdentityMessageKeys.EmailChangeFooter] = "وصلتك هذه الرسالة لأن شخصًا طلب نقل حساب في Diaspora إلى هذا العنوان. إذا لم تكن أنت، فتجاهل هذه الرسالة ولن يتغير شيء.",
            [IdentityMessageKeys.EmailChangeUnavailableSubject] = "حاول شخص استخدام عنوان البريد هذا في Diaspora",
            [IdentityMessageKeys.EmailChangeUnavailableBody] = "طلب شخص مسجّل الدخول إلى حساب في Diaspora تغيير عنوان بريده الإلكتروني إلى هذا العنوان. هذا العنوان مرتبط بحساب في Diaspora بالفعل، لذلك لم يتغير شيء. إذا كنت أنت، فسجّل الدخول بهذا العنوان بدلًا من ذلك. وإن لم تكن أنت، فلا داعي لفعل أي شيء.",
            [IdentityMessageKeys.EmailChangeRequestedSubject] = "طُلب تغيير عنوان بريدك الإلكتروني في Diaspora",
            [IdentityMessageKeys.EmailChangeRequestedBody] = "طلب شخص مسجّل الدخول إلى حسابك في Diaspora تغيير عنوان بريده الإلكتروني إلى {0}. لن يتغير شيء ما لم يؤكد ذلك العنوان خلال {1} ساعة، وحتى ذلك الحين يبقى هذا العنوان هو الذي تسجّل الدخول به.\n\nإذا لم تكن أنت، فغيّر كلمة المرور أو أعد تعيينها الآن. فذلك يلغي التغيير ويسجّل الخروج من جميع الأجهزة الأخرى.",
            [IdentityMessageKeys.EmailChangeCompletedSubject] = "تم تغيير عنوان بريدك الإلكتروني في Diaspora",
            [IdentityMessageKeys.EmailChangeCompletedBody] = "أصبح عنوان البريد الذي تسجّل به الدخول إلى Diaspora هو {0}، وتم تسجيل الخروج من جميع الأجهزة الأخرى. لن يتلقى هذا العنوان رسائل الحساب بعد الآن.\n\nإذا لم تكن أنت، فتواصل مع دعم Diaspora فورًا.",
            [IdentityMessageKeys.PhoneChangeRequestedSubject] = "طُلب تغيير رقم هاتفك في Diaspora",
            [IdentityMessageKeys.PhoneChangeRequestedBody] = "طلب شخص مسجّل الدخول إلى حسابك في Diaspora تغيير رقم هاتفه إلى {0}. لن يتغير شيء ما لم يُؤكَّد ذلك الرقم خلال {1} دقيقة، وحتى ذلك الحين يبقى رقم حسابك كما هو.\n\nإذا لم تكن أنت، فغيّر كلمة المرور أو أعد تعيينها الآن. فذلك يسجّل الخروج من جميع الأجهزة الأخرى ويوقف التغيير.",
            [IdentityMessageKeys.PhoneChangeCompletedSubject] = "تم تغيير رقم هاتفك في Diaspora",
            [IdentityMessageKeys.PhoneChangeCompletedBody] = "أصبح رقم الهاتف في حسابك على Diaspora هو {0}، وتم تسجيل الخروج من جميع الأجهزة الأخرى. من الآن فصاعدًا ستصل إلى هذا الرقم الرموز التي نرسلها إليك برسالة نصية.\n\nإذا لم تكن أنت، فتواصل مع دعم Diaspora فورًا.",
            [IdentityMessageKeys.AccountDeletionRequestedSubject] = "سيتم حذف حسابك على Diaspora",
            [IdentityMessageKeys.AccountDeletionRequestedBody] = "طلبت حذف حسابك على Diaspora. أصبح الحساب الآن مخفيًا، وتم تسجيل الخروج من جميع الأجهزة، وسيُحذف في {0}.\n\nإذا غيّرت رأيك، فسجّل الدخول قبل ذلك التاريخ وسيبقى حسابك. وإذا لم تكن أنت، فسجّل الدخول الآن وغيّر كلمة المرور.",
            [IdentityMessageKeys.AccountDeletionCancelledSubject] = "لن يتم حذف حسابك على Diaspora",
            [IdentityMessageKeys.AccountDeletionCancelledBody] = "سجّلت الدخول إلى حسابك على Diaspora، لذلك أُلغي الحذف الذي طلبته وأصبح حسابك ظاهرًا من جديد.\n\nإذا كنت لا تزال تريد حذفه، فاطلب ذلك مرة أخرى من الإعدادات. وإذا لم تكن أنت، فغيّر كلمة المرور الآن.",
            [IdentityMessageKeys.AccountDeletionPostponedSubject] = "لم نتمكن من حذف حسابك على Diaspora بعد",
            [IdentityMessageKeys.AccountDeletionPostponedBody] = "كان من المقرر حذف حسابك على Diaspora، لكن يجب تسوية بعض الأمور أولًا:\n\n{0}\n\nسيبقى حسابك مخفيًا، وسنحاول مرة أخرى في {1}. لتسويتها، سجّل الدخول، وهذا يلغي الحذف، ثم اطلب الحذف من جديد بعد الانتهاء منها.",
            [IdentityMessageKeys.AccountDeletionCompletedSubject] = "تم حذف حسابك على Diaspora",
            [IdentityMessageKeys.AccountDeletionCompletedBody] = "تم حذف حسابك على Diaspora كما طلبت. أُزيل منه اسمك ورقم هاتفك وعنوان بريدك الإلكتروني وصورتك، ولم يعد بالإمكان تسجيل الدخول إليه.\n\nهذه آخر رسالة نرسلها إلى هذا العنوان.",
            [IdentityMessageKeys.RefreshTokenRequired] = "رمز التحديث مطلوب.",
            [IdentityMessageKeys.CurrentPasswordRequired] = "كلمة المرور الحالية مطلوبة.",
            [IdentityMessageKeys.DeviceIdentifierRequired] = "معرّف الجهاز مطلوب.",
            [IdentityMessageKeys.DeviceIdentifierLength] = "معرّف الجهاز طويل جدًا.",
            [IdentityMessageKeys.PlatformUnknown] = "هذه المنصة غير معروفة.",
            [IdentityMessageKeys.PushTokenLength] = "رمز الإشعارات طويل جدًا.",
            [IdentityMessageKeys.ReasonRequired] = "السبب مطلوب.",
            [IdentityMessageKeys.ReasonLength] = "السبب طويل جدًا.",
            [IdentityMessageKeys.TrustOutcomeUnknown] = "نتيجة قرار الثقة هذه غير معروفة.",
            [IdentityMessageKeys.UserIdRequired] = "معرّف المستخدم مطلوب.",
            [IdentityMessageKeys.NotesLength] = "الملاحظات طويلة جدًا.",
            [IdentityMessageKeys.ReasonCodeRequired] = "اختر سببًا من القائمة.",
            [IdentityMessageKeys.ReasonCodeUnknown] = "هذا السبب ليس من القائمة.",
            [IdentityMessageKeys.ReasonTooShort] = "اكتب 10 أحرف على الأقل لتوضيح السبب.",
            [IdentityMessageKeys.NoteRequired] = "الملاحظة مطلوبة."
        };

        return new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["en"] = english.ToFrozenDictionary(StringComparer.Ordinal),
            ["fr"] = french.ToFrozenDictionary(StringComparer.Ordinal),
            ["pt"] = portuguese.ToFrozenDictionary(StringComparer.Ordinal),
            ["ar"] = arabic.ToFrozenDictionary(StringComparer.Ordinal)
        }.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
