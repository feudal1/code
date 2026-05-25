#pragma once
#include "resource.h"
#include "cduiBaseDialog.h"
// CCrxDialog dialog
class CCrxDialog : public CAdUiBaseDialog
{
	DECLARE_DYNAMIC(CCrxDialog)

public:
	CCrxDialog(CWnd* pParent = NULL);   // standard constructor
	virtual ~CCrxDialog();

// Dialog Data
	enum { IDD = IDD_CRX_MODAL };

protected:
	virtual void DoDataExchange(CDataExchange* pDX);    // DDX/DDV support

	DECLARE_MESSAGE_MAP()
public:
	CEdit m_editXPT;
	CEdit m_editYPT;
	CEdit m_editZPT;
//	CString m_strXPT;
protected:
//	int m_strxPT;
	CString m_strXPT;
public:
	CString m_strYPT;
protected:
	CString m_strZPT;
public:
	virtual BOOL OnInitDialog();
	afx_msg void OnClickedButtonPoint();
	afx_msg void OnKillfocusEditXpt();
	afx_msg void OnKillfocusEditYpt();
	afx_msg void OnKillfocusEditZpt();
private:
	void DisplayPoint(void);
public:
	afx_msg void OnClose();
};
