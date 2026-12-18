import { expect, test } from '@playwright/test';

test('the existing login, a delivery note and the old tracking address', async ({ page }) => {
  await page.goto('/account');
  await page.getByLabel('Password').fill('parcel');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/account$/);
  const note = page.getByLabel('Delivery note');
  const save = page.getByRole('button', { name: 'Save note' });
  await note.fill('   ');
  await save.click();
  await expect(page.getByRole('alert')).toHaveText('Enter a note');
  await expect(note).toHaveValue('   ');
  await note.fill('Reception');
  await save.click();
  await expect(page.getByText('Saved note: Reception', { exact: true })).toBeVisible();
  await page.getByRole('link', { name: 'Track parcel to Leiden' }).click();
  await expect(page).toHaveURL(/\/track\.aspx\?id=1$/);
  await expect(page.locator('body')).toHaveText('Leiden');
  await page.goBack();
  await expect(page.getByRole('heading', { name: 'Ada’s parcels' })).toBeVisible();
});
