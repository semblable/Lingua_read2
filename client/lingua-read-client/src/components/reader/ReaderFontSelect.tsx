import type { ChangeEventHandler } from 'react';
import { Form } from 'react-bootstrap';
import { READER_FONTS, readerFontOption } from '../../utils/readerAppearance';

export default function ReaderFontSelect({ value, onChange }: {
  value?: string;
  onChange: ChangeEventHandler<HTMLSelectElement>;
}) {
  return (
    <Form.Select name="textFont" value={readerFontOption(value).value} onChange={onChange}>
      {READER_FONTS.map(option => (
        <option key={option.value} value={option.value}>{option.label}</option>
      ))}
    </Form.Select>
  );
}
