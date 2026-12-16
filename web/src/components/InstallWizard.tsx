'use client';

import React, { useMemo, useState } from 'react';
import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Badge,
  Body1,
  Body1Strong,
  Button,
  Caption1,
  Checkbox,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  ProgressBar,
  Tab,
  TabList,
  ToggleButton,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowDownload20Regular,
  Checkmark20Regular,
  Copy20Regular,
  ShieldCheckmark20Regular,
} from '@fluentui/react-icons';
import { INSTALLER_URLS, type ReleaseAssetSummary } from '@/lib/constants';

type ArchChoice = 'x64' | 'arm64';
type InstallMethod = 'powershell' | 'bundle' | 'appinstaller';
type ErrorCode = '0x800B0109' | '0x80D03002' | 'higher-version';

const ERROR_SOLUTIONS: Record<ErrorCode, { title: string; cause: string; fix: string }> = {
  '0x800B0109': {
    title: 'This app package is not signed with a trusted certificate (0x800B0109)',
    cause: 'LumiereMediaPlayer.cer was not imported into Local Machine > Trusted People (often placed in Current User by mistake).',
    fix: 'Run the PowerShell Quick Install command above in an Administrator terminal, or re-import LumiereMediaPlayer.cer under Local Machine > Trusted People.',
  },
  '0x80D03002': {
    title: 'App package cannot be opened (0x80D03002 / ARM64 CVE-2021-43890)',
    cause: 'Windows 11 blocks opening browser-downloaded .appinstaller links or App Installer fails across redirects on ARM64 devices.',
    fix: 'Use PowerShell Quick Install above, or download the raw .msixbundle and double-click it directly.',
  },
  'higher-version': {
    title: 'A higher version of this app is already installed',
    cause: 'A newer Test pre-release or local developer build is currently installed on this PC.',
    fix: 'Open Windows Settings > Apps > Installed apps, uninstall Lumière Media Player first, then run the installer.',
  },
};

const useStyles = makeStyles({
  shell: {
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
    boxShadow: tokens.shadow8,
    overflow: 'hidden',
  },
  toolbar: {
    backgroundColor: tokens.colorNeutralBackground3,
    ...shorthands.borderBottom('1px', 'solid', tokens.colorNeutralStroke2),
    ...shorthands.padding(tokens.spacingVerticalM, tokens.spacingHorizontalXXL),
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
  },
  body: {
    minWidth: 0,
    ...shorthands.padding(tokens.spacingVerticalXXL, tokens.spacingHorizontalXXL),
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXL,
    '@media (max-width: 640px)': {
      ...shorthands.padding(tokens.spacingVerticalL, tokens.spacingHorizontalM),
    },
  },
  tabScroll: {
    width: '100%',
    maxWidth: '100%',
    overflowX: 'auto',
  },
  codeBar: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
    backgroundColor: tokens.colorNeutralBackground3,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke1),
    borderRadius: tokens.borderRadiusLarge,
    ...shorthands.padding(tokens.spacingVerticalM, tokens.spacingHorizontalL),
  },
  codeText: {
    fontFamily: 'Consolas, monospace',
    fontSize: tokens.fontSizeBase200,
    wordBreak: 'break-all',
  },
  checklistGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
    gap: tokens.spacingHorizontalM,
    '@media (max-width: 768px)': {
      gridTemplateColumns: '1fr',
    },
  },
  stepCard: {
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusLarge,
    ...shorthands.padding(tokens.spacingVerticalL, tokens.spacingHorizontalL),
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
  },
  errorDecoder: {
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusLarge,
    ...shorthands.padding(tokens.spacingVerticalL, tokens.spacingHorizontalL),
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
  },
});

export function InstallWizard({
  initialArch,
  latestRelease,
}: {
  initialArch: ArchChoice;
  latestRelease: ReleaseAssetSummary | null;
}) {
  const styles = useStyles();
  const [arch, setArch] = useState<ArchChoice>(initialArch);
  const [method, setMethod] = useState<InstallMethod>('powershell');
  const [copiedKey, setCopiedKey] = useState<string | null>(null);
  const [completedSteps, setCompletedSteps] = useState<boolean[]>([false, false, false, false]);
  const [selectedError, setSelectedError] = useState<ErrorCode>('0x800B0109');

  const bundleUrl = latestRelease?.bundleUrl || INSTALLER_URLS.releasesPage;
  const progressValue = useMemo(
    () => completedSteps.filter(Boolean).length / completedSteps.length,
    [completedSteps],
  );

  const toggleStep = (index: number, checked: boolean) => {
    setCompletedSteps((prev) => prev.map((v, i) => (i === index ? checked : v)));
  };

  const copyCommand = async (key: string, value: string) => {
    try {
      await navigator.clipboard.writeText(value);
      setCopiedKey(key);
      window.setTimeout(() => setCopiedKey(null), 2200);
    } catch { }
  };

  const activeError = ERROR_SOLUTIONS[selectedError];

  return (
    <div className={styles.shell}>
      <div className={styles.toolbar}>
        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px' }}>
          <Body1Strong>Target PC:</Body1Strong>
          <ToggleButton size="small" checked={arch === 'x64'} onClick={() => setArch('x64')}>
            Windows x64 (Intel / AMD)
          </ToggleButton>
          <ToggleButton size="small" checked={arch === 'arm64'} onClick={() => setArch('arm64')}>
            Windows ARM64 (Snapdragon / Copilot+)
          </ToggleButton>
        </div>

        <Badge appearance="tint" color={arch === 'arm64' ? 'important' : 'brand'}>
          {arch === 'arm64'
            ? 'ARM64 Tip: PowerShell Quick Install recommended'
            : 'Universal .msixbundle supports x64 & ARM64'}
        </Badge>
      </div>

      <div className={styles.body}>
        <div className={styles.tabScroll}>
          <TabList
            selectedValue={method}
            aria-label="Choose installation method"
            onTabSelect={(_, data) => setMethod(data.value as InstallMethod)}
          >
            <Tab value="powershell">PowerShell Quick Install (Recommended)</Tab>
            <Tab value="bundle">Signed .msixbundle + .cer</Tab>
            <Tab value="appinstaller">.appinstaller Feed</Tab>
          </TabList>
        </div>

        {method === 'powershell' && (
          <div>
            <Body1 style={{ display: 'block', marginBottom: '10px' }}>
              Run inside <strong>Terminal (Admin)</strong> or <strong>PowerShell (Admin)</strong>. It detects{' '}
              <strong>{arch.toUpperCase()}</strong>, trusts the certificate in <code>LocalMachine\TrustedPeople</code>, and installs cleanly in one command:
            </Body1>
            <div className={styles.codeBar}>
              <code className={styles.codeText}>{INSTALLER_URLS.quickInstallCommand}</code>
              <Button
                appearance="primary"
                icon={copiedKey === 'ps' ? <Checkmark20Regular /> : <Copy20Regular />}
                onClick={() => copyCommand('ps', INSTALLER_URLS.quickInstallCommand)}
              >
                {copiedKey === 'ps' ? 'Copied' : 'Copy Command'}
              </Button>
            </div>
          </div>
        )}

        {method === 'bundle' && (
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '12px', alignItems: 'center' }}>
            <Button
              as="a"
              href={bundleUrl}
              appearance="primary"
              size="large"
              icon={<ArrowDownload20Regular />}
            >
              Download .msixbundle {latestRelease?.bundleSize ? `(${latestRelease.bundleSize})` : ''}
            </Button>
            <Button
              as="a"
              href={INSTALLER_URLS.certificate}
              appearance="secondary"
              size="large"
              icon={<ShieldCheckmark20Regular />}
            >
              Download Certificate (.cer)
            </Button>
            <Button
              as="a"
              href={INSTALLER_URLS.installScript}
              appearance="outline"
              size="large"
            >
              Download install.ps1
            </Button>
          </div>
        )}

        {method === 'appinstaller' && (
          <div style={{ display: 'flex', flexDirection: 'column', rowGap: '12px' }}>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: '12px' }}>
              <Button
                as="a"
                href={INSTALLER_URLS.appInstaller}
                appearance="primary"
                size="large"
                icon={<ArrowDownload20Regular />}
              >
                Open LumiereMediaPlayer.appinstaller
              </Button>
              <Button
                as="a"
                href={INSTALLER_URLS.certificate}
                appearance="secondary"
                size="large"
                icon={<ShieldCheckmark20Regular />}
              >
                Download Certificate (.cer)
              </Button>
            </div>

            {arch === 'arm64' && (
              <MessageBar intent="warning">
                <MessageBarBody>
                  <MessageBarTitle>ARM64 Windows 11 Advisory</MessageBarTitle>
                  Browser-opened <code>.appinstaller</code> links can fail with <code>0x80D03002</code> (CVE-2021-43890). Use PowerShell Quick Install or the raw <code>.msixbundle</code>.
                </MessageBarBody>
              </MessageBar>
            )}
          </div>
        )}

        <div>
          <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: '6px' }}>
            <Body1Strong>Interactive Setup Checklist</Body1Strong>
            <Caption1>{Math.round(progressValue * 100)}% completed</Caption1>
          </div>
          <ProgressBar value={progressValue} />

          <div className={styles.checklistGrid} style={{ marginTop: '14px' }}>
            <div className={styles.stepCard}>
              <Checkbox
                checked={completedSteps[0]}
                label="1. Enable Developer Mode"
                onChange={(_, data) => toggleStep(0, !!data.checked)}
              />
              <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                Windows Settings (Win + I) &rarr; System &rarr; For developers &rarr; Turn Developer Mode ON.
              </Caption1>
            </div>

            <div className={styles.stepCard}>
              <Checkbox
                checked={completedSteps[1]}
                label="2. Trust LumiereMediaPlayer.cer"
                onChange={(_, data) => toggleStep(1, !!data.checked)}
              />
              <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                Import into Local Machine &rarr; Trusted People (PowerShell Quick Install does this automatically).
              </Caption1>
            </div>

            <div className={styles.stepCard}>
              <Checkbox
                checked={completedSteps[2]}
                label={`3. Install ${arch.toUpperCase()} Signed Bundle`}
                onChange={(_, data) => toggleStep(2, !!data.checked)}
              />
              <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                Double-click the .msixbundle or let install.ps1 deploy the native binary cleanly.
              </Caption1>
            </div>

            <div className={styles.stepCard}>
              <Checkbox
                checked={completedSteps[3]}
                label="4. User-Controlled Updates"
                onChange={(_, data) => toggleStep(3, !!data.checked)}
              />
              <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                Check manually or enable automatic update alerts inside Lumière Settings at any time.
              </Caption1>
            </div>
          </div>
        </div>

        <div className={styles.errorDecoder}>
          <Body1Strong>Quick Error Code Troubleshooter</Body1Strong>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px' }}>
            <ToggleButton size="small" checked={selectedError === '0x800B0109'} onClick={() => setSelectedError('0x800B0109')}>
              Error 0x800B0109
            </ToggleButton>
            <ToggleButton size="small" checked={selectedError === '0x80D03002'} onClick={() => setSelectedError('0x80D03002')}>
              Error 0x80D03002 (ARM64)
            </ToggleButton>
            <ToggleButton size="small" checked={selectedError === 'higher-version'} onClick={() => setSelectedError('higher-version')}>
              Higher Version Installed
            </ToggleButton>
          </div>

          <Accordion collapsible defaultOpenItems={['err-detail']}>
            <AccordionItem value="err-detail">
              <AccordionHeader>{activeError.title}</AccordionHeader>
              <AccordionPanel>
                <Body1 style={{ display: 'block', marginBottom: '4px' }}>
                  <strong>Cause:</strong> {activeError.cause}
                </Body1>
                <Body1 style={{ display: 'block' }}>
                  <strong>Fix:</strong> {activeError.fix}
                </Body1>
              </AccordionPanel>
            </AccordionItem>
          </Accordion>
        </div>
      </div>
    </div>
  );
}
