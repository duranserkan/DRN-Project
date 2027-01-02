// Require the HTML used by each journey. xUnit owns the complete route and access inventory.
export const requiredRenders = {
    home: ['GET /Home'],
    signup: [
        'GET /User/Register',
        'GET /User/ConfirmEmail',
        'POST /User/ConfirmEmail',
        'GET /User/Management/EnableAuthenticator',
    ],
    'password-recovery': ['GET /User/ForgotPassword', 'GET /User/ResetPassword'],
    resend: ['GET /User/ResendConfirmationEmail'],
    'strict-navigation': ['GET /User/Login', 'GET /User/LoginWith2Fa'],
    'lax-navigation': ['GET /User/LoginWith2Fa', 'GET /User/Profile/Details'],
    logout: ['GET /User/Logout'],
    'profile-edit': ['GET /User/Profile/Details', 'GET /User/Profile/Edit'],
    picture: ['GET /User/Profile/Picture'],
    setup: ['GET /System/Setup'],
    'admin-recovery': ['GET /System/RecoverAuthenticator'],
    htmx: ['GET /Test/Htmx'],
    developer: ['GET /Test/DeveloperView'],
    compilation: ['GET /compilation-fixture'],
    'footer-navigation': ['GET /Privacy', 'GET /Terms', 'GET /Security', 'GET /Contact', 'GET /Faq'],
    'boosted-heading': ['GET /User/Login'],
    'boosted-history': ['GET /Privacy', 'GET /Terms'],
    'home-revisits': ['GET /'],
    'feedback-account-switch': ['GET /Home', 'GET /User/Profile/Details'],
    'feedback-retention': ['GET /Test/Htmx'],
    notifications: ['GET /Home'],
    sidebar: ['GET /Home'],
};

export type Scenario = keyof typeof requiredRenders;
export const requiredScenarios = Object.keys(requiredRenders);
