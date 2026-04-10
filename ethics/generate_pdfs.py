"""Generate Participant Information Sheet and Consent Form PDFs."""
from fpdf import FPDF

FONT = "Helvetica"
MARGIN = 20
W = 210 - 2 * MARGIN  # A4 usable width


class Doc(FPDF):
    def __init__(self):
        super().__init__()
        self.set_auto_page_break(auto=True, margin=25)
        self.set_margins(MARGIN, MARGIN, MARGIN)

    def heading(self, text, size=16):
        self.set_font(FONT, "B", size)
        self.multi_cell(W, size * 0.5, text)
        self.ln(2)

    def subheading(self, text, size=12):
        self.set_font(FONT, "B", size)
        self.multi_cell(W, size * 0.45, text)
        self.ln(1)

    def body(self, text):
        self.set_font(FONT, "", 10)
        self.multi_cell(W, 5, text)
        self.ln(2)

    def bullet(self, text):
        self.set_font(FONT, "", 10)
        x = self.get_x()
        self.cell(5, 5, "-")
        self.multi_cell(W - 5, 5, text)
        self.ln(1)

    def field(self, label, width=80):
        self.set_font(FONT, "", 10)
        self.cell(width, 7, label + ":")
        self.cell(W - width, 7, "___________________________________")
        self.ln(8)

    def checkbox(self, text):
        self.set_font(FONT, "", 10)
        x = self.get_x()
        self.cell(12, 5, "[    ]")
        self.multi_cell(W - 12, 5, text)
        self.ln(2)

    def line_separator(self):
        y = self.get_y()
        self.line(MARGIN, y, 210 - MARGIN, y)
        self.ln(4)


# ── Participant Information Sheet ──────────────────────────────────────────

def build_info_sheet():
    pdf = Doc()
    pdf.add_page()

    pdf.heading("Participant Information Sheet")
    pdf.line_separator()

    pdf.subheading("Study Title")
    pdf.body(
        "User Evaluation of Smart Motion Editing: An AI-Powered Text-to-Motion "
        "Animation Tool for Unity"
    )

    pdf.subheading("Researcher")
    pdf.body("Jack Smith, School of Computer Science, University of Sheffield")

    pdf.subheading("Supervisor")
    pdf.body("Dr Zhixiang Chen, School of Computer Science, University of Sheffield")

    pdf.line_separator()

    pdf.subheading("What is the purpose of this study?")
    pdf.body(
        "This study is part of a dissertation project that has developed a Unity Editor "
        "plugin called MotionGen. The plugin allows users to generate character animations "
        "from text descriptions using artificial intelligence, and to edit and refine those "
        "animations without leaving Unity. The purpose of this evaluation is to compare the "
        "usability and workflow efficiency of the MotionGen plugin against an existing "
        "industry-standard text-to-motion workflow. The findings will form a core part of "
        "the dissertation."
    )

    pdf.subheading("Why have I been invited to take part?")
    pdf.body(
        "You have been invited because you are aged 18 or over and have some familiarity "
        "with the Unity game engine and/or character animation. We are recruiting 10-15 "
        "participants with varying levels of animation experience."
    )

    pdf.subheading("Do I have to take part?")
    pdf.body(
        "No. Participation is entirely voluntary. You may decline to take part without "
        "giving a reason. If you do decide to take part, you are free to withdraw at any "
        "time during or after the session without giving a reason and without any negative "
        "consequences. If you withdraw, all your data will be securely deleted."
    )

    pdf.subheading("What will taking part involve?")
    pdf.body(
        "You will attend a single remote session lasting approximately 75-90 minutes. "
        "The session will take place in one of two ways: either you will be given remote "
        "control access to a pre-configured computer with all required software already "
        "set up, or you will set up the required software on your own computer and share "
        "your screen with the researcher. The researcher will confirm the arrangement "
        "when scheduling your session. During the session you will:"
    )
    pdf.bullet(
        "Complete a short pre-study questionnaire about your experience with Unity and "
        "animation (5 minutes)."
    )
    pdf.bullet(
        "Receive a guided briefing on each of the two animation tools being compared "
        "(10 minutes each)."
    )
    pdf.bullet(
        "Complete a set of structured animation tasks using each tool, such as generating "
        "a walking animation, editing part of an existing clip, and populating a scene with "
        "animations for multiple characters (20-25 minutes per tool)."
    )
    pdf.bullet(
        "Complete usability questionnaires after using each tool and a comparative "
        "questionnaire at the end (15-20 minutes total)."
    )
    pdf.bullet(
        "Take part in a brief interview (5-10 minutes) comparing the two tools."
    )
    pdf.body(
        "You will be encouraged to think aloud as you work, but this is optional. With your "
        "consent, your screen and audio will be recorded for later analysis. You may decline "
        "recording and still participate."
    )

    pdf.subheading("Are there any risks to taking part?")
    pdf.body(
        "The risks are minimal. You will be using software on a computer and answering "
        "questions about your experience. You may experience mild frustration if you find "
        "the software difficult to use, but you may skip any task or stop at any time. "
        "The study does not involve sensitive or personal topics."
    )

    pdf.subheading("What are the benefits of taking part?")
    pdf.body(
        "There are no direct personal benefits. Your feedback will help evaluate and "
        "improve a tool designed to make animation workflows more accessible. You will have "
        "the opportunity to try a novel AI-powered animation tool."
    )

    pdf.subheading("Will I be paid?")
    pdf.body("No. Participation is voluntary and uncompensated.")

    pdf.subheading("What data will be collected?")
    pdf.bullet("Pre-study questionnaire responses (age range, role, experience level).")
    pdf.bullet(
        "Task performance data (completion, time taken, errors) recorded by the researcher."
    )
    pdf.bullet("Post-study questionnaire responses (usability ratings, free-text feedback).")
    pdf.bullet(
        "Screen recordings of the task phases (optional, with your explicit consent)."
    )
    pdf.bullet(
        "Audio recordings of think-aloud and interview phases (optional, with your "
        "explicit consent)."
    )

    pdf.subheading("How will my data be used and stored?")
    pdf.body(
        "All data will be pseudonymised: your responses and performance data will be "
        "recorded under a participant ID (e.g., P01), not your name. A separate mapping "
        "file linking your ID to your contact details will be stored in a password-protected "
        "file and deleted within 2 weeks of the final session.\n\n"
        "Screen and audio recordings will be transcribed by the researcher and then deleted "
        "no later than 3 months after the final session. Transcripts will have any "
        "identifying information removed.\n\n"
        "Pseudonymised data will be stored on encrypted university-managed storage and "
        "retained for the standard dissertation retention period (up to 5 years), then "
        "securely destroyed. Signed consent forms will be retained for the same period.\n\n"
        "You will not be identified in the dissertation or any publication. Quotes will be "
        "attributed by participant ID and experience tier only (e.g., \"P07, Intermediate\")."
    )

    pdf.subheading("What is the legal basis for processing my data?")
    pdf.body(
        "Under UK GDPR, the legal basis for processing your contact details is legitimate "
        "interest (for scheduling). The legal basis for processing audio/video recordings "
        "is your consent, which you may withdraw at any time."
    )

    pdf.subheading("What are my data protection rights?")
    pdf.body(
        "You have the right to access, rectify, or request erasure of your personal data. "
        "You have the right to withdraw consent for recording at any time. You have the "
        "right to lodge a complaint with the Information Commissioner's Office (ICO) if "
        "you are concerned about how your data is handled."
    )

    pdf.subheading("Who can I contact?")
    pdf.body(
        "Researcher: Jack Smith - jsmith65@sheffield.ac.uk\n"
        "Supervisor: Dr Zhixiang Chen - Zhixiang.Chen@sheffield.ac.uk\n"
        "Head of Department: Professor Heidi Christensen - heidi.christensen@sheffield.ac.uk\n"
        "University Research Ethics & Integrity: researchintegrity@sheffield.ac.uk"
    )

    pdf.line_separator()
    pdf.body(
        "Thank you for considering taking part in this study. Please keep this information "
        "sheet for your records."
    )

    return pdf


# ── Consent Form ───────────────────────────────────────────────────────────

def build_consent_form():
    pdf = Doc()
    pdf.add_page()

    pdf.heading("Participant Consent Form")
    pdf.line_separator()

    pdf.subheading("Study Title")
    pdf.body(
        "User Evaluation of Smart Motion Editing: An AI-Powered Text-to-Motion "
        "Animation Tool for Unity"
    )

    pdf.subheading("Researcher")
    pdf.body("Jack Smith, School of Computer Science, University of Sheffield")

    pdf.subheading("Supervisor")
    pdf.body("Dr Zhixiang Chen, School of Computer Science, University of Sheffield")

    pdf.line_separator()

    pdf.body(
        "Please read each statement below and place an X in the box to confirm your "
        "agreement. If you have any questions, please ask the researcher before signing."
    )
    pdf.ln(2)

    items = [
        "I have read and understood the participant information sheet (dated [DATE], version [X]).",
        "I have had the opportunity to ask questions about the study and have received satisfactory answers.",
        "I understand that my participation is voluntary and that I am free to withdraw at any time without giving a reason and without any negative consequences.",
        "I understand that if I withdraw, my data will be securely deleted.",
        "I consent to my questionnaire responses and task performance data being collected and used as described in the information sheet.",
        "I understand that my data will be pseudonymised and stored securely on encrypted university-managed storage.",
        "I understand that I will not be identified in the dissertation or any subsequent publications.",
    ]

    for item in items:
        pdf.checkbox(item)

    pdf.ln(2)
    pdf.subheading("Optional consent for recording")
    pdf.body(
        "Screen and audio recording are optional. You may decline either or both and "
        "still participate in the study."
    )
    pdf.ln(1)

    pdf.checkbox(
        "I consent to my screen being recorded during the task phases of the session."
    )
    pdf.checkbox(
        "I consent to audio being recorded during the think-aloud and interview phases "
        "of the session."
    )
    pdf.body(
        "I understand that recordings will be used for transcription and analysis only, "
        "and will be deleted no later than 3 months after the final study session."
    )

    pdf.ln(6)
    pdf.line_separator()

    pdf.field("Participant name", 40)
    pdf.field("Signature", 40)
    pdf.field("Date", 40)

    pdf.ln(4)

    pdf.field("Researcher name", 40)
    pdf.field("Signature", 40)
    pdf.field("Date", 40)

    pdf.ln(6)
    pdf.line_separator()

    pdf.set_font(FONT, "I", 9)
    pdf.multi_cell(W, 4,
        "Contact details:\n"
        "Researcher: Jack Smith - jsmith65@sheffield.ac.uk\n"
        "Supervisor: Dr Zhixiang Chen - Zhixiang.Chen@sheffield.ac.uk\n"
        "Head of Department: Professor Heidi Christensen - heidi.christensen@sheffield.ac.uk\n"
        "University Research Ethics & Integrity: researchintegrity@sheffield.ac.uk"
    )

    return pdf


# ── Generate ───────────────────────────────────────────────────────────────

if __name__ == "__main__":
    info = build_info_sheet()
    info.output("Participant_Information_Sheet.pdf")
    print("Created: Participant_Information_Sheet.pdf")

    consent = build_consent_form()
    consent.output("Consent_Form.pdf")
    print("Created: Consent_Form.pdf")
