import React, { useState } from 'react';
import { Form, Button, Alert, Row, Col, Card } from 'react-bootstrap';
import type { Settings } from '../../contexts/SettingsContext';
import type { SettingsChangeHandler } from './AppearanceSettings';
import SecretKeyField from './SecretKeyField';

interface DiscordSettingsProps {
  settings: Settings;
  handleChange: SettingsChangeHandler;
  onSaveProviderKey: (field: string, value: string) => Promise<void> | void;
  onClearProviderKey: (field: string) => Promise<void> | void;
  onSetBrowserTimezone: () => void;
  reportPeriod: string;
  setReportPeriod: (period: string) => void;
  reportDays: number;
  setReportDays: (days: number) => void;
  isSendingReport: boolean;
  reportMessage: { type?: string; text?: string };
  onSendReportNow: () => void;
}

const DiscordSettings = ({
  settings,
  handleChange,
  onSaveProviderKey,
  onClearProviderKey,
  onSetBrowserTimezone,
  reportPeriod,
  setReportPeriod,
  reportDays,
  setReportDays,
  isSendingReport,
  reportMessage,
  onSendReportNow
}: DiscordSettingsProps) => {
  // What is in the offset box while it has focus. The setting only takes whole numbers, so without
  // this a cleared box or a lone "-" would snap straight back to the saved value.
  const [offsetDraft, setOffsetDraft] = useState<string | null>(null);
  const [reportDaysDraft, setReportDaysDraft] = useState<string | null>(null);

  return (
    <>
      <div className="settings-control-group">
        <Form.Group className="mb-3" controlId="discordWeeklyReportEnabled">
          <Form.Check
            type="switch"
            name="discordWeeklyReportEnabled"
            label="Send me a weekly activity report on Discord"
            checked={settings.discordWeeklyReportEnabled}
            onChange={handleChange}
          />
        </Form.Group>

        <SecretKeyField
          controlId="discordWebhookUrl"
          label="Discord Webhook URL"
          field="discordWebhookUrl"
          hasValue={settings.hasDiscordWebhookUrl}
          onSave={onSaveProviderKey}
          onClear={onClearProviderKey}
          placeholder="https://discord.com/api/webhooks/..."
          className="mb-0"
          helpText="Create a webhook in your Discord channel settings and paste the URL here."
        />
      </div>

      <div className="settings-control-group">
        <Row>
          <Col md={6}>
            <Form.Group className="mb-3" controlId="discordWeeklyReportDayOfWeek">
              <Form.Label>Report Day</Form.Label>
              <Form.Select
                name="discordWeeklyReportDayOfWeek"
                value={settings.discordWeeklyReportDayOfWeek}
                onChange={handleChange}
              >
                <option value="Monday">Monday</option>
                <option value="Tuesday">Tuesday</option>
                <option value="Wednesday">Wednesday</option>
                <option value="Thursday">Thursday</option>
                <option value="Friday">Friday</option>
                <option value="Saturday">Saturday</option>
                <option value="Sunday">Sunday</option>
              </Form.Select>
            </Form.Group>
          </Col>
          <Col md={6}>
            <Form.Group className="mb-3" controlId="discordWeeklyReportHourLocal">
              <Form.Label>Report Hour (Local)</Form.Label>
              <Form.Select
                name="discordWeeklyReportHourLocal"
                value={settings.discordWeeklyReportHourLocal}
                onChange={handleChange}
              >
                {Array.from({ length: 24 }, (_, hour) => (
                  <option key={hour} value={hour}>
                    {hour.toString().padStart(2, '0')}:00
                  </option>
                ))}
              </Form.Select>
            </Form.Group>
          </Col>
        </Row>

        <Form.Group className="mb-0" controlId="discordTimezoneOffsetMinutes">
          <Form.Label>Timezone Offset (minutes from UTC)</Form.Label>
          <Form.Control
            type="number"
            name="discordTimezoneOffsetMinutes"
            step="any"
            onWheel={(e) => e.currentTarget.blur()}
            value={offsetDraft ?? settings.discordTimezoneOffsetMinutes}
            onChange={(event) => {
              setOffsetDraft(event.target.value);
              handleChange(event);
            }}
            onBlur={() => setOffsetDraft(null)}
            min={-840}
            max={840}
          />
          <div className="mt-2">
            <Button variant="outline-secondary" size="sm" onClick={onSetBrowserTimezone}>
              Use browser timezone
            </Button>
          </div>
          <Form.Text className="text-muted">
            Example: UTC+2 is 120, UTC-5 is -300.
          </Form.Text>
        </Form.Group>
      </div>

      <div className="settings-control-group">
        <Card className="border-0" style={{ background: 'transparent' }}>
          <Card.Body className="px-0">
            <Card.Title as="h6" className="fw-semibold">Send Report Now</Card.Title>
            <Card.Text className="text-muted small">
              Send a summary of your reading, listening, vocabulary, SRS, and goals for the selected timeframe.
            </Card.Text>
            {reportMessage.text && (
              <Alert variant={reportMessage.type} className="mt-2">
                {reportMessage.text}
              </Alert>
            )}
            <Row className="mb-3">
              <Col md={6}>
                <Form.Group controlId="reportPeriod">
                  <Form.Label>Report Period</Form.Label>
                  <Form.Select
                    value={reportPeriod}
                    onChange={(e) => setReportPeriod(e.target.value)}
                  >
                    <option value="week">Last 7 days</option>
                    <option value="month">Last 30 days</option>
                    <option value="year">Last 365 days</option>
                    <option value="all">All time</option>
                    <option value="days">Custom days</option>
                  </Form.Select>
                </Form.Group>
              </Col>
              <Col md={6}>
                <Form.Group controlId="reportDays">
                  <Form.Label>Custom Days</Form.Label>
                  <Form.Control
                    type="number"
                    min={1}
                    max={3650}
                    step="any"
                    value={reportDaysDraft ?? reportDays}
                    disabled={reportPeriod !== 'days'}
                    onChange={(e) => {
                      setReportDaysDraft(e.target.value);
                      const parsed = parseInt(e.target.value, 10);
                      if (!isNaN(parsed) && parsed >= 1 && parsed <= 3650) {
                        setReportDays(parsed);
                      }
                    }}
                    onBlur={() => {
                      if (reportDaysDraft !== null) {
                        const parsed = parseInt(reportDaysDraft, 10);
                        if (isNaN(parsed) || parsed < 1) {
                          setReportDays(1);
                        } else if (parsed > 3650) {
                          setReportDays(3650);
                        } else {
                          setReportDays(parsed);
                        }
                        setReportDaysDraft(null);
                      }
                    }}
                    onWheel={(e) => e.currentTarget.blur()}
                    onKeyDown={(e) => {
                      if (e.key === 'ArrowUp') {
                        e.preventDefault();
                        const val = reportDaysDraft !== null ? parseInt(reportDaysDraft, 10) : reportDays;
                        const current = isNaN(val) || val < 1 ? 1 : val;
                        const next = Math.min(3650, current + 1);
                        setReportDaysDraft(String(next));
                        setReportDays(next);
                      } else if (e.key === 'ArrowDown') {
                        e.preventDefault();
                        const val = reportDaysDraft !== null ? parseInt(reportDaysDraft, 10) : reportDays;
                        const current = isNaN(val) || val <= 1 ? 1 : val;
                        const next = Math.max(1, current - 1);
                        setReportDaysDraft(String(next));
                        setReportDays(next);
                      }
                    }}
                  />
                </Form.Group>
              </Col>
            </Row>
            <Button
              variant="primary"
              size="sm"
              onClick={onSendReportNow}
              disabled={isSendingReport || (reportPeriod === 'days' && (!reportDays || reportDays <= 0))}
            >
              {isSendingReport ? 'Sending...' : 'Send Report Now'}
            </Button>
          </Card.Body>
        </Card>
      </div>
    </>
  );
};

export default DiscordSettings;
