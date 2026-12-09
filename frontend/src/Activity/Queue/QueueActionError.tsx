import React from 'react';
import Alert from 'Components/Alert';
import IconButton from 'Components/Link/IconButton';
import { icons, kinds } from 'Helpers/Props';
import translate from 'Utilities/String/translate';
import styles from './QueueActionError.module.css';

interface QueueActionErrorProps {
  error: string;
  onDismiss: () => void;
}

function QueueActionError({ error, onDismiss }: QueueActionErrorProps) {
  return (
    <Alert kind={kinds.DANGER}>
      <div className={styles.actionError}>
        <div className={styles.message} role="alert">
          {error}
        </div>

        <IconButton
          name={icons.CLOSE}
          title={translate('Close')}
          aria-label={translate('Close')}
          onPress={onDismiss}
        />
      </div>
    </Alert>
  );
}

export default QueueActionError;
