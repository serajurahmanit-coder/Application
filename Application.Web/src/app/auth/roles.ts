export const fixedRoles = [
  'Super Admin',
  'Admin',
  'Manager',
  'Support',
  'Accountant',
  'User',
] as const;
export type FixedRole = (typeof fixedRoles)[number];
export const rolePermissions: Record<FixedRole, string> = {
  'Super Admin': 'Full access',
  Admin: 'Manage Users',
  Manager: 'Manage Customers',
  Support: 'Handle Tickets',
  Accountant: 'Payments & Reports',
  User: 'General User',
};
export const roleLanding: Record<FixedRole, string> = {
  'Super Admin': '/admin',
  Admin: '/admin',
  Manager: '/customers',
  Support: '/tickets',
  Accountant: '/payments',
  User: '/home',
};
