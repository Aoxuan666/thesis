# MDPI *Animals* Full-English Submission Package & Pre-Flight Checklist

- **Submission Manuscript**: `Broiler_Visual_Weight_Estimation_Animals_Manuscript_EN.docx` (cloud-built on GitHub Actions `ubuntu-latest`, plaintext OOXML verified)
- **Source Draft**: `肉鸡视觉估重_引言扩充_33篇文献版(1).docx` (commit `10fb950`)
- **Target Journal**: *Animals* (MDPI, ISSN 2076-2615)

## 1. Automated Compliance Verification

- **Simple Summary**: `165` words (MDPI *Animals* limit ≤ 200 words; lay language, zero citations, zero acronyms)
- **Abstract**: `182` words (MDPI *Animals* limit ≤ 200 words; single structured paragraph, no subheadings)
- **Keywords**: 8 semicolon-separated keywords tailored to *Animals* / PLF indexing
- **Template & Branding**: All *Agriculture* headers, footers, and logo removed; replaced with *Animals* branding; `<w:bidi/>` removed so all 7 tables and first-page header render strictly Left-to-Right
- **Figure Localization (100% English)**:
  - Figures 2, 3, 4, 7: native English retained pixel-intact
  - Figures 1, 5, 6, 8: all Chinese labels cleanly replaced with publication-grade English and MDPI `(unit)` notation while preserving 100% of original photos, scatter points, and error bars
  - Figures 9, 10: axis units standardized from `/ g` to MDPI `(g)`
  - Redundant original Figure 5 and orphaned `image7.png` / `image12.png` removed; Figures 1–10 and Tables 1–7 all cited sequentially in text
- **Equations & References**: 14 native OMML equations (Eqs. 1, 7, 11, 13 verified); 34 references strictly sequential `[1]`–`[34]` in MDPI ACS style (including newly added Liang et al., *Animals* 2024, 14, 2985 as `[29]` and standardized English citation for `[17]`)
- **Core Framing**: Fixed-parameter GBDT presented consistently as the standardized reference regressor; RF outperformance (50.48 g with B+I; 50.71 g with B) and Ridge degradation analyzed transparently; all mentions of undefined `Chengde` and internal audit jargon removed

## 2. Author Action Items Before Uploading to Susy (MDPI Submission System)

Search `[To be` inside the `.docx` to fill in the remaining author-specific metadata left as placeholders per your instructions:

1. **Title Page**: Full author names, corresponding author `*`, ORCID IDs, affiliations, postal addresses, and corresponding email.
2. **Section 2.8**: Exact fixed hyperparameters used for RF (`n_estimators`, `max_depth`, `max_features`) and Ridge (`alpha`) from the original experiment script.
3. **Back Matter**:
   - **Author Contributions** (CRediT roles)
   - **Funding** (grant numbers or no external funding statement)
   - **Institutional Review Board Statement** (Ethics Committee name, protocol code, and approval date, or formal non-invasive farm monitoring waiver)
   - **Data Availability Statement** (finalize repository URL / request contact)
   - **Acknowledgments** (assistants, farm site, and GenAI disclosure if applicable)
4. **Supplementary Files (S1–S5)**: Prepare English versions of Files S1–S5 referenced in Supplementary Materials before final upload.
