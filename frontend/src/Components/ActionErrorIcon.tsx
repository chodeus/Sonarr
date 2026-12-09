import React from 'react';
import Icon from 'Components/Icon';
import Tooltip from 'Components/Tooltip/Tooltip';
import { icons, kinds, tooltipPositions } from 'Helpers/Props';

interface ActionErrorIconProps {
  error: string;
  label: string;
}

// Beside its action's button, not on it: a tap on the button would run the action again
function ActionErrorIcon({ error, label }: ActionErrorIconProps) {
  return (
    <Tooltip
      anchor={<Icon name={icons.DANGER} kind={kinds.DANGER} />}
      accessibleLabel={label}
      anchorRole="img"
      tooltip={error}
      position={tooltipPositions.TOP}
    />
  );
}

export default ActionErrorIcon;
