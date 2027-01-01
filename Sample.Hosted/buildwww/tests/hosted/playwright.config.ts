import { defineConfig } from '@playwright/test';
import { managed, origin, suites } from './control.ts';

const probe = managed && process.env.DRN_PRIVACY_PROBE === '1';
const wsEndpoint = process.env.DRN_BROWSER_WS;
if (managed && process.env.SAMPLE_EXPECT_STRICT !== 'true') throw new Error('Strict navigation must be required');
const unsafeOutput = process.argv.some((arg) =>
    /^--(?:trace|debug|ui(?:-host|-port)?|(?:add-)?reporter)(?:=|$)/.test(arg),
);
const debugging = process.env.DEBUG || process.env.PWDEBUG || process.env.PWTEST_WATCH;
if (unsafeOutput || debugging || process.env.PW_TEST_REPORTER)
    throw new Error('Disable debugging, recording and custom reporters for hosted tests');
process.env.PLAYWRIGHT_NO_COPY_PROMPT = '1';

const manual = ['home', 'layout', 'identity', 'identityNavigation', 'publicVisits'];
const journeys = managed ? '**/*.spec.ts' : manual.map((name) => `**/${name}.spec.ts`);

export default defineConfig({
    testDir: '.',
    testMatch: probe ? '**/privacy.probe.ts' : journeys,
    forbidOnly: managed || !!process.env.CI,
    workers: 1,
    retries: 0,
    timeout: 60_000,
    reporter: [['./hostedReporter.ts']],
    use: {
        trace: 'off',
        screenshot: 'off',
        video: 'off',
        ...(managed && wsEndpoint
            ? {
                  connectOptions: {
                      wsEndpoint,
                      exposeNetwork: suites.map((suite) => new URL(origin(suite)).host).join(','),
                  },
              }
            : {}),
    },
});
