using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// The wording for Jobs' messages.
/// <para>
/// <b>The interview templates are where the localization machinery earns its keep.</b>
/// <c>scheduledat</c> is declared with the <c>datetime</c> format, so the renderer converts it into
/// the candidate's own time zone and culture — and the employer's zone travels as a separate value
/// so the message can name both clocks. A candidate in Lagos reading an interview time in Berlin's
/// wall clock is the worst bug this module could ship, and it is one missing format hint away.
/// </para>
/// <para>
/// <b>A candidate's messages open My applications and an employer's open Hiring.</b> Those are the
/// screens that say where an application stands, and both lead on to the job. The app has none for one
/// interview or one offer.
/// </para>
/// </summary>
public sealed class JobsNotificationTemplateContributor : INotificationTemplateContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates()
    {
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobApplicationReceived,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/job/applications",
            Description = "Acknowledges an application to the candidate.",
            Variables =
            [
                new TemplateVariableSeed { Name = "jobid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Application received",
                    Body = "Your application has been sent. You will hear here as soon as the employer responds.",
                    ShortBody = "Your application has been sent."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobApplicationForEmployer,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/job/hiring",
            Description = "Tells an employer an application is waiting. B13.1.",
            Variables =
            [
                new TemplateVariableSeed { Name = "jobid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",

                    // No candidate name and no candidate detail. Jobs keeps an applicant's
                    // profile off the published contract, and a notification is a prompt to open
                    // the screen where that information properly lives.
                    Title = "New application",
                    Body = "You have a new application waiting for review.",
                    ShortBody = "New application received."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobShortlisted,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.High,
            RouteTemplate = "/job/applications",
            Description = "A candidate was shortlisted.",
            Variables =
            [
                new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" },
                new TemplateVariableSeed { Name = "employername", Sample = "Kite Labs" },
                new TemplateVariableSeed { Name = "jobid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You have been shortlisted",
                    Body = "{employername} has shortlisted you for {jobtitle}.",
                    ShortBody = "Shortlisted for {jobtitle}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobInterviewScheduled,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.High,
            RouteTemplate = "/job/applications",
            Description = "An interview was scheduled or moved.",
            Variables =
            [
                new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" },
                new TemplateVariableSeed { Name = "employername", Sample = "Kite Labs" },
                new TemplateVariableSeed
                {
                    Name = "scheduledat",
                    Format = TemplateVariable.DateTimeFormat,
                    Sample = "Thursday 14 March at 14:00"
                },
                new TemplateVariableSeed { Name = "mode", Sample = "Video" },
                new TemplateVariableSeed { Name = "jobid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Interview confirmed",
                    Body = "Your {mode} interview with {employername} for {jobtitle} is on {scheduledat}, your local time.",
                    ShortBody = "Interview with {employername} on {scheduledat}."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Entretien confirmé",
                    Body = "Votre entretien {mode} avec {employername} pour {jobtitle} aura lieu le {scheduledat}, à votre heure locale.",
                    ShortBody = "Entretien avec {employername} le {scheduledat}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobInterviewReminder,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/job/applications",
            Description = "Sent a day before an interview.",

            // Two days. A reminder about an interview that has happened is worse than none, so the
            // retention sweep clears it rather than leaving it in the inbox to confuse somebody.
            RetentionPeriod = null,
            Variables =
            [
                new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" },
                new TemplateVariableSeed { Name = "employername", Sample = "Kite Labs" },

                // "tomorrow at 14:00", or "today at 17:00" for an interview booked the same morning,
                // which is sent at once: counted from the day the reminder arrives, not when written.
                new TemplateVariableSeed
                {
                    Name = "scheduledat",
                    Format = TemplateVariable.WhenFormat,
                    Sample = "tomorrow at 14:00"
                },
                new TemplateVariableSeed { Name = "jobid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Interview {scheduledat}",
                    Body = "A reminder: your interview with {employername} for {jobtitle} is {scheduledat}, your local time.",
                    ShortBody = "With {employername}, for {jobtitle}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobOfferExtended,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.High,
            RouteTemplate = "/job/applications",
            Description = "An employer made an offer.",
            Variables =
            [
                new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" },
                new TemplateVariableSeed { Name = "employername", Sample = "Kite Labs" },
                new TemplateVariableSeed
                {
                    Name = "salary", Format = TemplateVariable.CurrencyFormat, Sample = "62000 GBP"
                },
                new TemplateVariableSeed { Name = "salaryperiod", Sample = "Yearly" },
                new TemplateVariableSeed
                {
                    Name = "expiresat", Format = TemplateVariable.DateFormat, Sample = "21 March"
                },
                new TemplateVariableSeed { Name = "jobid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You have an offer",
                    Body = "{employername} has offered you {jobtitle} at {salary} {salaryperiod}. It is open until {expiresat}.",
                    ShortBody = "{employername} offered you {jobtitle}."
                }
            ],
            Actions =
            [
                new TemplateActionSeed
                {
                    Key = "view", Label = "View offer", RouteTemplate = "/job/applications"
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobOfferReminder,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.High,
            RouteTemplate = "/job/applications",
            Description = "Sent two days before an offer lapses.",
            Variables =
            [
                new TemplateVariableSeed { Name = "employername", Sample = "Kite Labs" },
                new TemplateVariableSeed
                {
                    Name = "expiresat", Format = TemplateVariable.DateFormat, Sample = "21 March"
                },
                new TemplateVariableSeed { Name = "jobid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your offer expires soon",
                    Body = "The offer from {employername} is open until {expiresat}. Answer before then to keep it.",
                    ShortBody = "Your offer from {employername} expires {expiresat}."
                }
            ]
        };

        // 22 Dec 2026. They name the job and nobody else: not the employer, whose owner may have asked to be
        // forgotten, and not the candidate, for the same reason. Each opens the reader's own list, where the
        // job, the application and what was said about it are.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobInterviewCancelled,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.High,
            RouteTemplate = "/job/applications",
            Description = "An interview still to come was called off. For the candidate.",
            Variables =
            [
                new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" },
                new TemplateVariableSeed
                {
                    Name = "scheduledat", Format = TemplateVariable.DateTimeFormat, Sample = "Thu 14 Mar · 14:00"
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Interview cancelled",
                    Body = "Your interview for {jobtitle} on {scheduledat}, your local time, has been cancelled. "
                        + "You do not need to attend.",
                    ShortBody = "Your interview for {jobtitle} on {scheduledat} has been cancelled."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobInterviewCancelledByCandidate,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.High,
            RouteTemplate = "/job/hiring",
            Description = "A candidate called off an interview still to come. For the employer.",
            Variables =
            [
                new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" },
                new TemplateVariableSeed
                {
                    Name = "scheduledat", Format = TemplateVariable.DateTimeFormat, Sample = "Thu 14 Mar · 14:00"
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Interview cancelled",
                    Body = "A candidate for {jobtitle} has cancelled their interview on {scheduledat}, your local time.",
                    ShortBody = "A candidate for {jobtitle} has cancelled their interview on {scheduledat}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobApplicationWithdrawn,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/job/hiring",
            Description = "A candidate withdrew their application. For the employer.",
            Variables = [new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" }],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Application withdrawn",
                    Body = "A candidate has withdrawn their application for {jobtitle}.",
                    ShortBody = "A candidate has withdrawn their application for {jobtitle}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobApplicationEmployerClosed,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/job/applications",
            Description = "An application ended because the employer itself closed. For the candidate.",
            Variables = [new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" }],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your application has ended",
                    Body = "The employer behind {jobtitle} has closed their account, so nobody can answer your "
                        + "application. It was not a decision about you.",
                    ShortBody = "The employer behind {jobtitle} has closed their account."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.JobOfferWithdrawn,
            CategoryKey = NotificationCategoryKeys.Jobs,
            Priority = NotificationPriority.High,
            RouteTemplate = "/job/applications",
            Description = "An offer the candidate could still have answered was taken back.",
            Variables = [new TemplateVariableSeed { Name = "jobtitle", Sample = "Senior React Native Developer" }],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Offer withdrawn",
                    Body = "The offer for {jobtitle} has been withdrawn, so you can no longer accept it.",
                    ShortBody = "The offer for {jobtitle} has been withdrawn."
                }
            ]
        };
    }
}
