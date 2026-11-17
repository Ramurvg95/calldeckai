# Spec Delta

## Purpose

Lets a restaurant owner turn photos or a PDF of their menu into a draft menu, read by AI and checked by the owner
before it is published, and makes the menu import usable by people who do not know spreadsheets.

## ADDED Requirements

### Requirement: Menu photos and PDFs are read into the import preview

An owner SHALL be able to upload up to 10 photos (JPEG, PNG, HEIC/HEIF converted in the browser) or one PDF of up to
10 pages, and the system SHALL read them into menu rows (category, item, description, price, tags, choices) shown in
the same preview as a spreadsheet import, with every problem named by row. The system SHALL NOT change the draft or
the live menu until the owner accepts the preview, and SHALL NOT change the live menu until the owner publishes.

#### Scenario: A clear menu photo
- **WHEN** an owner uploads two photos of a printed menu and chooses Read my menu
- **THEN** the preview lists the categories and items with prices and choices, and accepting it puts them in the
  draft; callers still hear the previous live menu

#### Scenario: Something could not be read
- **WHEN** a price on a photo is unreadable
- **THEN** that item is shown with a problem ("price not read") and the preview cannot be accepted until it is fixed
  or removed

#### Scenario: Not a menu
- **WHEN** the photos contain no menu
- **THEN** the owner is told nothing could be read and nothing changes

### Requirement: Reading is limited and leaves no copies

The system SHALL allow at most 30 pages read per business per day, SHALL delete uploaded files once read (and in any
case within a day), and SHALL NOT log the files or their text. Only owners of a restaurant SHALL be able to start a
read, and a read SHALL belong to one business.

#### Scenario: The daily limit
- **WHEN** a business has read 30 pages today and starts another read
- **THEN** it is refused with when it can try again, and nothing is sent to the AI service

#### Scenario: Another business's read
- **WHEN** a member of another business asks for a read's status or files
- **THEN** it is not found

### Requirement: Photo reading can be switched off

When no AI service is configured, the system SHALL hide photo and PDF reading and keep the spreadsheet import working.

#### Scenario: Not configured
- **WHEN** `MenuReader:Provider` is `none`
- **THEN** the import panel accepts spreadsheets only and says photo reading is not available yet

### Requirement: The import panel is usable without knowing spreadsheets

The import panel SHALL offer a large drop-or-choose area that names the accepted kinds of files, a camera option on
devices that have one, the chosen files with their names (and thumbnails for photos) and a way to remove each, and one
action to read them; pasting CSV SHALL remain available as a secondary option. It SHALL be usable with a keyboard and
a screen reader.

#### Scenario: Choosing files
- **WHEN** an owner drops three photos on the panel
- **THEN** the three are listed with thumbnails and a Remove button each, and Read my menu is enabled
