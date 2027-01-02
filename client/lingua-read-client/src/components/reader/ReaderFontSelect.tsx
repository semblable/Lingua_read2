import type { ChangeEventHandler } from 'react';
import { Form } from 'react-bootstrap';
import { READER_FONTS, readerFontOption } from '../../utils/readerAppearance';

export default function ReaderFontSelect({ value, onChange, size }: {
  value?: string | null;
  size?: 'sm';
  onChange: ChangeEventHandler<HTMLSelectElement>;
}) {
  return (
    <Form.Select size={size} name="textFont" value={readerFontOption(value).value} onChange={onChange}>
      {READER_FONTS.map(option => (
        <option key={option.value} value={option.value}>{option.label}</option>
      ))}
    </Form.Select>
  );
}
