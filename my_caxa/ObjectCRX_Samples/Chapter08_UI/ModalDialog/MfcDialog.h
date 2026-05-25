#pragma once

#include "resource.h"

// CMfcDialog dialog

class CMfcDialog : public CDialog
{
	DECLARE_DYNAMIC(CMfcDialog)

public:
	CMfcDialog(CWnd* pParent = NULL);   // standard constructor
	virtual ~CMfcDialog();

// Dialog Data
	enum { IDD = IDD_MFC_MODAL };

protected:
	virtual void DoDataExchange(CDataExchange* pDX);    // DDX/DDV support

	DECLARE_MESSAGE_MAP()
};
