import React from 'react';
import Icon from 'Components/Icon';
import Tooltip from 'Components/Tooltip/Tooltip';
import { icons, kinds, tooltipPositions } from 'Helpers/Props';
import translate from 'Utilities/String/translate';

interface GrabErrorIconProps {
  grabError: string;
}

// Beside the grab button, not on it: a tap on the button would grab again
function GrabErrorIcon({ grabError }: GrabErrorIconProps) {
  return (
    <Tooltip
      anchor={<Icon name={icons.DANGER} kind={kinds.DANGER} />}
      accessibleLabel={translate('InteractiveSearchGrabError')}
      anchorRole="img"
      tooltip={grabError}
      position={tooltipPositions.TOP}
    />
  );
}

export default GrabErrorIcon;
