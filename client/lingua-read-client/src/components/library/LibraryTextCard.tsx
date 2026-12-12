import React, { useState } from 'react';
import { Card, Badge } from 'react-bootstrap';
import { Link, useNavigate } from 'react-router-dom';
import { useSortable } from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import { formatDate } from '../../utils/helpers';
import type { LibraryText, SelectableType } from '../../utils/store';
import ComprehensibilityBadge from '../shared/ComprehensibilityBadge';
import { CARD_INTERACTIVE_SELECTOR } from './cardClicks';
import { normalizeMediaUrl } from './mediaUrl';
import { StudyImage } from '../StudyImage';

interface LibraryTextCardProps {
  text: LibraryText;
  isSelected: boolean;
  onSelect: (id: number, type: SelectableType) => void;
  onItemClick?: (id: number, type: SelectableType, e: React.MouseEvent) => void;
}

const LibraryTextCard = ({ text, isSelected, onSelect, onItemClick }: LibraryTextCardProps) => {
  const navigate = useNavigate();
  const {
    attributes,
    listeners,
    setNodeRef,
    setActivatorNodeRef,
    transform,
    transition,
    isDragging
  } = useSortable({
    id: `text-${text.textId}`,
    data: { type: 'text', id: text.textId, item: text }
  });

  const style = {
    transform: CSS.Transform.toString(transform),
    transition,
    opacity: isDragging ? 0.5 : 1
  };

  // A news article's lead photo; a file that can't be loaded is left out rather than shown broken.
  const photo = normalizeMediaUrl(text.imagePath);
  const [photoFailed, setPhotoFailed] = useState(false);

  return (
    <div ref={setNodeRef} style={style} data-selectable-id={text.textId} data-selectable-type="text">
      <Card
        className={`h-100 shadow-sm ${isSelected ? 'border-primary border-2' : ''}`}
        style={{ cursor: 'pointer' }}
        onClick={(e) => {
          if ((e.ctrlKey || e.metaKey || e.shiftKey) && onItemClick) {
            e.preventDefault();
            onItemClick(text.textId!, 'text', e); // textId is always server-provided on rendered cards
            return;
          }
          if ((e.target as HTMLElement).closest(CARD_INTERACTIVE_SELECTOR)) return;
          navigate(`/texts/${text.textId}`);
        }}
      >
        {photo && !photoFailed && (
          // Decorative: the title right below says what it shows.
          <StudyImage
            className="card-img-top library-cover library-text-photo"
            src={photo}
            alt=""
            loading="lazy"
            onError={() => setPhotoFailed(true)}
          />
        )}
        <Card.Body className="d-flex flex-column">
          <div className="d-flex align-items-start mb-1">
            <div
              ref={setActivatorNodeRef}
              className="me-2 d-flex align-items-center"
              data-drag-handle
              {...attributes}
              {...listeners}
              aria-label={`Move ${text.title ?? 'text'}`}
              style={{ cursor: 'grab', color: '#adb5bd' }}
            >
              <i className="bi bi-grip-vertical"></i>
            </div>
            <div className="flex-grow-1" style={{ minWidth: 0 }}>
              <Card.Title as="h6" className="library-card-title mb-0" title={text.title ?? undefined}>
                {text.isAudioLesson && <i className="bi bi-headphones me-1" title="Audio Lesson"></i>}
                {text.isFinished && <i className="bi bi-check-circle-fill text-success me-1" title="Completed"></i>}
                {text.title}
              </Card.Title>
            </div>
            <div className="form-check ms-1" onClick={(e) => e.stopPropagation()}>
              <input
                className="form-check-input"
                type="checkbox"
                checked={isSelected}
                onChange={() => onSelect(text.textId!, 'text')}
                aria-label={`Select ${text.title ?? 'text'}`}
              />
            </div>
          </div>
          <div className="d-flex align-items-center gap-2 mb-2">
            <small className="text-muted">{text.languageName}</small>
            {text.tag && <Badge bg="secondary" style={{ fontSize: '0.65rem' }}>{text.tag}</Badge>}
          </div>
          <small className="text-muted mt-auto">
            {formatDate(text.createdAt ?? '')}
            {(text.totalWords ?? 0) > 0 && <> &middot; {text.totalWords!.toLocaleString()} words</>}
          </small>
          <div className="mt-1 d-flex flex-wrap align-items-center gap-2">
            <ComprehensibilityBadge
              totalWords={text.totalWords}
              unknownWords={text.unknownWords}
              unknownWordPercentage={text.unknownWordPercentage}
            />
            <small className="text-muted text-nowrap" title={`Read ${text.readCount ?? 0} times`} aria-label={`Read passes: ${text.readCount ?? 0}`}>
              <i className="bi bi-book me-1" aria-hidden="true" />{text.readCount ?? 0}×
            </small>
            {text.isAudioLesson && (
              <small className="text-muted text-nowrap" title={`Listened ${text.listenCount ?? 0} times`} aria-label={`Listened passes: ${text.listenCount ?? 0}`}>
                <i className="bi bi-headphones me-1" aria-hidden="true" />{text.listenCount ?? 0}×
              </small>
            )}
          </div>
        </Card.Body>
        <Card.Footer className="p-2 bg-transparent border-top-0">
          <Link to={`/texts/${text.textId}`} className="btn btn-outline-primary btn-sm w-100">
            {text.isAudioLesson ? 'Listen' : 'Read'}
          </Link>
        </Card.Footer>
      </Card>
    </div>
  );
};

export default LibraryTextCard;
