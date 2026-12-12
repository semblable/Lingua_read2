const grant = new URLSearchParams(typeof location === 'undefined' ? '' : location.hash.slice(1));
export const grantAction = grant.get('account');
export const grantToken = grant.get('token');
export const hasGrant = () => !!grantToken && !!grantAction && ['enroll','verify','reset-password','verify-email','bootstrap'].includes(grantAction);
if (hasGrant()) history.replaceState(null, '', location.pathname);
