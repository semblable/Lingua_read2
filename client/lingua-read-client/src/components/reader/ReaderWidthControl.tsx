import { useId } from 'react';
import { Form } from 'react-bootstrap';
import {
  FULL_READER_CONTENT_WIDTH, MAX_READER_CONTENT_WIDTH, MIN_READER_CONTENT_WIDTH
} from '../../utils/readerAppearance';

// Reserve the last slider position for filling the available reading area.
const fullWidthPosition = MAX_READER_CONTENT_WIDTH + 1;

export default function ReaderWidthControl({ width, onChange }: {
  width: number;
  onChange: (width: number) => void;
}) {
  const id = useId();
  const isFullWidth = width === FULL_READER_CONTENT_WIDTH;
  const displayedWidth = isFullWidth ? 'Full width' : `${width} px`;

  return <>
    <div className="d-flex justify-content-between align-items-baseline gap-2">
      <Form.Label htmlFor={id} className="reader-width-label mb-1">Text column width</Form.Label>
      <span className="small" aria-hidden="true">{displayedWidth}</span>
    </div>
    <Form.Range id={id} min={MIN_READER_CONTENT_WIDTH} max={fullWidthPosition} step={1}
      value={isFullWidth ? fullWidthPosition : width} aria-valuetext={displayedWidth}
      onChange={event => {
        const value = Number(event.currentTarget.value);
        onChange(value === fullWidthPosition ? FULL_READER_CONTENT_WIDTH : value);
      }} />
    <div className="d-flex justify-content-between small" aria-hidden="true">
      <span>Narrow</span>
      <span>Full width</span>
    </div>
  </>;
}
