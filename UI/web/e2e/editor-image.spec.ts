/**
 * A formatted clip that contains a picture (Word text + image) must show that
 * picture in the inbox row and inside the rich-text editor.
 */
import { test, expect } from '@playwright/test'
import { fileURLToPath, pathToFileURL } from 'node:url'

const PAGE = pathToFileURL(fileURLToPath(new URL('../dist/index.html', import.meta.url))).href + '?mock=picture'

test('word picture stays in the row and in the editor', async ({ page }) => {
  await page.goto(PAGE)
  await page.waitForSelector('.row')
  const rowImg = page.locator('.row .clip-rich img')
  await expect(rowImg).toBeVisible()
  expect(await rowImg.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0)

  await page.keyboard.press('F2')
  const overlay = page.locator('.editor-overlay')
  const body = overlay.locator('.ProseMirror')
  await expect(overlay).toBeVisible()
  await expect(body).toContainText('Hello before the picture.')
  await expect(body).toContainText('Hello after the picture.')
  const editorImg = body.locator('img[alt="red pixel"]')
  await expect(editorImg).toBeVisible()
  expect(await editorImg.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0)
  const html = await body.innerHTML()
  const picture = html.indexOf('alt="red pixel"')
  expect(html.indexOf('Hello before')).toBeLessThan(picture)
  expect(picture).toBeLessThan(html.indexOf('Hello after'))

  await editorImg.click()
  await expect(editorImg).toHaveClass(/ProseMirror-selectednode/)
  const outline = await editorImg.evaluate((img) => getComputedStyle(img).outlineStyle)
  expect(outline).not.toBe('none')

  await editorImg.click({ button: 'right' })
  await page.getByRole('menuitem', { name: 'Copy image' }).click()
  await expect.poll(() => page.evaluate(() => (window as unknown as { __mockCopiedImage?: string }).__mockCopiedImage ?? '')).toMatch(/^iVBORw0KGgo/)
})
