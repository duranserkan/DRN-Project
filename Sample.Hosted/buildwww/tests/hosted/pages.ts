import type { Host, PageOwner } from './pageCoverage';

function smoke(page: string, heading: string, status = 200, pattern = page.slice(1)) {
    return { page, heading, status, pattern, access: 'anonymous', scenario: 'smoke' + page };
}

export const publicPages = [
    smoke('/HomeAnonymous', 'Welcome to DRN Framework', 200, ''),
    smoke('/Privacy', 'Privacy'),
    smoke('/Terms', 'Terms'),
    smoke('/Security', 'Security'),
    smoke('/Contact', 'Contact'),
    smoke('/Faq', 'Frequently asked questions'),
    smoke('/BadRequest', 'Bad request', 400),
    smoke('/AccessDenied', 'Access denied', 403),
    smoke('/NotFound', 'Page not found', 404),
    smoke('/TooManyRequests', 'Too many attempts', 429),
    smoke('/SomethingWentWrong', 'Something went wrong', 500),
    smoke('/User/Lockout', 'Account temporarily locked'),
];

function diagnostics(host: Host): PageOwner[] {
    const shared = { host, area: 'Developer', access: 'mfa' };
    return [
        {
            ...shared,
            page: '/RuntimeExceptionPage',
            scenario: 'developer',
            exclusion: 'RuntimeExceptionPage requires a populated error model. The middleware aborts direct access.',
        },
        {
            ...shared,
            page: '/CompilationExceptionPage',
            scenario: 'compilation',
            exclusion: 'CompilationExceptionPage requires compiler failures. The middleware aborts direct access.',
        },
    ];
}

// Each entry owns a real selector. Multiple pages can be proven by the same continuous journey.
export const owners: PageOwner[] = [
    ...publicPages,
    { page: '/Home', access: 'mfa', scenario: 'home' },
    { page: '/User/Register', access: 'anonymous', scenario: 'signup' },
    { page: '/User/ConfirmEmail', access: 'anonymous', scenario: 'signup' },
    {
        page: '/User/ConfirmationResult',
        access: 'anonymous',
        scenario: 'signup',
        renderedByPost: {
            page: '/User/ConfirmEmail',
            reason: 'Direct requests return 404. Only the confirmation handler can supply the verified outcome.',
        },
    },
    { page: '/User/ResetPassword', access: 'anonymous', scenario: 'password-recovery' },
    { page: '/User/ForgotPassword', access: 'anonymous', scenario: 'password-recovery' },
    { page: '/User/ResendConfirmationEmail', access: 'anonymous', scenario: 'resend' },
    { page: '/User/Login', access: 'anonymous', scenario: 'strict-navigation' },
    { page: '/User/LoginWith2Fa', access: 'IdentityMfaChallenge', scenario: 'strict-navigation' },
    { page: '/User/Management/EnableAuthenticator', access: 'IdentityBrowserMfaEnrollment', scenario: 'signup' },
    { page: '/User/Logout', access: 'anonymous', scenario: 'logout' },
    { page: '/User/Profile/Details', access: 'mfa', scenario: 'profile-edit' },
    { page: '/User/Profile/Edit', access: 'mfa', scenario: 'profile-edit' },
    { page: '/User/Profile/Picture', access: 'mfa', scenario: 'picture' },
    { page: '/System/Setup', access: 'anonymous', scenario: 'setup' },
    { page: '/System/RecoverAuthenticator', access: 'roles:SystemAdmin', scenario: 'admin-recovery' },
    { page: '/Test/Htmx', access: 'TestPagesAccess', scenario: 'htmx' },
    { page: '/Test/DeveloperView', access: 'DrnDeveloperException', scenario: 'developer' },
    ...diagnostics('Sample'),
    ...diagnostics('Nexus'),
];

export const requiredScenarios = [
    ...new Set(owners.map((owner) => owner.scenario)),
    'diagnostic-denial',
    'boosted-heading',
    'boosted-history',
    'home-revisits',
    'feedback-account-switch',
    'feedback-retention',
    'notifications',
    'sidebar',
];
