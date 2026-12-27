# Widget gallery

Open **Personalise → Widgets → Open widget gallery** in Command Centre or the independent desktop. You can also right-click an empty part of the Daybreak desktop and choose **Widget gallery**.

Select **Add** under a widget and close the gallery with **Done**. Drag the widget to move it. **Hide** keeps a widget in the gallery. **Reset positions** arranges gallery widgets together in the middle of the desktop. It leaves the standard Daybreak widgets alone.

| Widget | What it shows |
| --- | --- |
| Focus timer | A 25-minute countdown. Start, pause, resume or reset it from the desktop. Hiding it or quitting Daybreak ends the session. |
| UTC clock | UTC time, your local time and the UTC date. |
| This week | The ISO week number, Monday through Sunday dates and progress through the week. |

## Share a widget

A widget is a small JSON document. Anyone can make one in a text editor.

1. Try the [studio example](../examples/widget.json) or create a countdown like the one below.
2. Choose **Import JSON**. Paste the text or edit the example. In Command Centre you can also select **Choose JSON file**.
3. Check the preview and click **Add widget**. Up to six custom widgets can be kept in the gallery.
4. Choose **Remove** to forget the imported copy. Daybreak leaves the original file untouched.

```json
{
  "version": 1,
  "title": "Exhibition opening",
  "date": "2030-05-07",
  "detail": "City studio, main gallery"
}
```

| Field | Format |
| --- | --- |
| `version` | Required. The number `1`. |
| `title` | Required. Up to 32 UTF-16 code units. |
| `detail` | Required. Up to 72 UTF-16 code units. |
| `value` | Display text, up to 24 UTF-16 code units. Use either `value` or `date`. |
| `percent` | Optional integer from 0 to 100 for the progress bar. Only available with `value`. |
| `date` | A calendar date in `YYYY-MM-DD` format. Daybreak counts days to or from this date using your local calendar. |

Use a single UTF-8 JSON object up to 4 KiB. Field names are case-sensitive. Use a single line of plain text for each label, with no leading or trailing spaces. Unknown keys, repeated keys and nulls are rejected. Hover over a widget to see longer labels.

## Local data and permissions

The gallery interprets only the fields listed above. It runs no scripts, fetches no remote data and provides no custom click actions. Import takes a snapshot. To change the saved text or percentage, remove the old card and import the updated JSON. Local file import requires an available file on a fixed or removable drive.

Command Centre saves the card contents, visibility and positions in `%LOCALAPPDATA%\Harten\Daybreak\widgets.json`. Choose text that is safe to display on your desktop. The shell preview and trial keep their own choices in memory for that session. They offer the JSON editor without a file picker.
